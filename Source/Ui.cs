// The app window with its tabs, settings and about, the tray menu, the hover popup and the tray icon states.
// How everything is drawn is in Look.cs. C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace ITunesScrobbler
{
    // a line of text painted on a page; changing it repaints just that line
    class PageText
    {
        readonly Control page;
        public readonly Rectangle R;
        public readonly TextFormatFlags Align;
        string text; Color color;
        public PageText(Control p, string t, Rectangle r, Color c, TextFormatFlags align) { page = p; text = t; R = align == TextFormatFlags.Right ? new Rectangle(r.X, r.Y, r.Width - 1, r.Height) : new Rectangle(r.X + 1, r.Y, r.Width - 1, r.Height); color = c; Align = align; }
        public string Text { get { return text; } set { if (text == value) return; text = value; page.Invalidate(R); } }
        public Color Color { get { return color; } set { if (color == value) return; color = value; page.Invalidate(R); } }
    }

    // One tab's page. Everything is placed in pixels inside a fixed width.
    class AppPage : Form
    {
        public const int Wd = 776;
        readonly List<PageText> texts = new List<PageText>();
        readonly List<Action<Graphics>> drawings = new List<Action<Graphics>>();

        public AppPage()
        {
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Ui();
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        // the pages live inside the app window: closing means closing that
        protected void CloseWindow()
        {
            var host = !TopLevel && Parent != null ? Parent.FindForm() : null;
            if (host != null) host.Close(); else Close();
        }

        public virtual void TabShown() { }        // each time the tab is opened
        protected virtual void Wheel(int delta) { }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            var win = !TopLevel && Parent != null ? Parent.FindForm() as AppWindow : null;
            if (win == null || !win.ScrollPage(e.Delta)) Wheel(e.Delta);
        }

        // how tall a list can be when it wants 'full' and the rest of the page needs 'rest': less on small screens
        protected static int Shrink(int full, int rest) { return Math.Max(150, Math.Min(full, AppWindow.PageRoom - rest)); }

        protected PageText Say(string text, int x, int y, int w, Color c, bool right = false)
        {
            var t = new PageText(this, text, new Rectangle(x, y, w, 17), c, right ? TextFormatFlags.Right : TextFormatFlags.Left);
            texts.Add(t);
            return t;
        }

        // "Last 30 days ─────────────── 5 a day". The returned text is the one on the right.
        protected PageText LastTitle;   // the title of the group made last
        protected PageText Group(string title, string right, int x, int y, int w)
        {
            var t = LastTitle = Say(title, x, y, w, Theme.Text);
            var r = right == null ? null : Say(right, x + w / 2, y, w / 2, Theme.Muted, true);
            drawings.Add(g => Theme.Groove(g, x + Theme.Width(t.Text, Font) + 10, x + w - (r == null || r.Text == "" ? 1 : Theme.Width(r.Text, Font) + 10), y + 9));
            return r;
        }

        protected T Put<T>(T c, int x, int y) where T : Control { c.Location = new Point(x, y); Controls.Add(c); return c; }
        protected T Put<T>(T c, int x, int y, int w, int h) where T : Control { c.SetBounds(x, y, w, h); Controls.Add(c); return c; }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
            foreach (var d in drawings) d(e.Graphics);
            foreach (var t in texts) if (t.R.IntersectsWith(e.ClipRectangle)) Theme.Draw(e.Graphics, t.Text, Font, t.R, t.Color, t.Align);
        }

        protected string ProfileUrl(Settings st, string tail) { return st.UserName != "" ? "https://www.last.fm/user/" + Uri.EscapeDataString(st.UserName) + tail : "https://www.last.fm"; }
    }

    // ================================================================ the app window: one window, a tab per page
    // A page is made the first time its tab is opened. The window keeps its width; its height follows the page.
    class AppWindow : VWindow
    {
        public static readonly string[] Tabs = { "stats", "history", "log", "settings", "about" };
        readonly Dictionary<string, Func<AppPage>> make;
        readonly Dictionary<string, AppPage> pages = new Dictionary<string, AppPage>();
        readonly Rectangle[] tabs = new Rectangle[Tabs.Length];
        const int SheetX = 13, SheetY = 62, Pad = 15, StatusH = 32;   // the sheet the tabs belong to, and the space inside it
        // how tall a page can be so the window still fits on the screen
        const int Frame = SheetY + Pad * 2 + StatusH + 1;
        public static int PageRoom { get { return Screen.PrimaryScreen.WorkingArea.Height - Frame; } }
        // the page shows through this; on very small screens it scrolls
        readonly Panel view = new Panel { BackColor = Theme.Bg };
        readonly VScroll viewBar = new VScroll { Visible = false, Step = 20 };
        string current = "";
        int hotTab = -1;
        string song = "", note = "", user = "";
        Color led = Color.Empty;

        public AppWindow(Icon icon, Dictionary<string, Func<AppPage>> factories) : base(true)
        {
            make = factories;
            Icon = icon;
            Text = "V's Last.fm Scrobbler";
            int x = SheetX;
            for (int i = 0; i < Tabs.Length; i++)
            {
                int w = Theme.Width(Title(Tabs[i]), Font) + 32;
                tabs[i] = new Rectangle(x, SheetY - 24, w, 25);
                x += w + 1;
            }
            view.Location = new Point(SheetX + Pad, SheetY + Pad);
            Controls.Add(view); Controls.Add(viewBar);
            viewBar.Moved += () => { AppPage p; if (pages.TryGetValue(current, out p)) p.Top = -viewBar.Pos; };
            FormClosed += (s, e) => { foreach (var p in pages.Values) try { p.Close(); } catch { } Crt.Free(); };
        }

        static string Title(string tab) { return char.ToUpperInvariant(tab[0]) + tab.Substring(1); }
        public string Current { get { return current; } }

        // the bar at the bottom: what's playing, and what happens with it
        public void SetStatus(string what, string detail, Color light, string account)
        {
            if (what == song && detail == note && light == led && account == user) return;
            song = what; note = detail; led = light; user = account;
            Invalidate(new Rectangle(0, Height - StatusH, Width, StatusH));
        }

        public void ShowTab(string name)
        {
            Func<AppPage> factory;
            if (!make.TryGetValue(name, out factory)) return;
            AppPage page;
            if (!pages.TryGetValue(name, out page))
            {
                page = factory();
                var size = page.ClientSize;
                page.TopLevel = false;
                page.FormBorderStyle = FormBorderStyle.None;
                page.ClientSize = size;
                page.Location = Point.Empty;
                view.Controls.Add(page);
                pages[name] = page;
                page.Show();
            }
            foreach (var kv in pages) if (kv.Key != name) kv.Value.Visible = false;
            page.Visible = true;
            page.BringToFront();
            current = name;

            var wa = Screen.FromControl(this).WorkingArea;
            int h = Math.Min(page.Height, Math.Max(200, wa.Height - Frame));
            bool scrolls = h < page.Height;
            view.Size = new Size(AppPage.Wd, h);
            viewBar.Bounds = new Rectangle(view.Right + 6, view.Top, viewBar.Width, h);
            viewBar.Set(page.Height, h, scrolls ? -page.Top : 0);
            viewBar.Visible = scrolls;
            page.Top = -viewBar.Pos;
            ClientSize = new Size(AppPage.Wd + (SheetX + Pad) * 2 + (scrolls ? 14 : 0), h + Frame);
            // a taller page mustn't push the window off the bottom of the screen
            if (Bottom > wa.Bottom) Top = Math.Max(wa.Top, wa.Bottom - Height);
            Invalidate();
            page.TabShown();
        }

        // the mouse wheel moves the page when it doesn't fit; false = it does
        public bool ScrollPage(int delta) { if (!viewBar.Visible) return false; viewBar.Wheel(delta); return true; }

        int TabAt(Point p) { for (int i = 0; i < tabs.Length; i++) if (tabs[i].Contains(p)) return i; return -1; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = TabAt(e.Location);
            if (e.Y >= TitleH) Cursor = i >= 0 && Tabs[i] != current ? Cursors.Hand : Cursors.Default;
            HotTab(i);
        }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); HotTab(-1); }
        void HotTab(int i) { if (i == hotTab) return; hotTab = i; Invalidate(new Rectangle(0, TitleH, Width, SheetY - TitleH + 2)); }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            int i = TabAt(e.Location);
            if (e.Button == MouseButtons.Left && i >= 0 && Tabs[i] != current) ShowTab(Tabs[i]);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            Theme.Edge(g, new Rectangle(SheetX, SheetY, Width - SheetX * 2, Height - StatusH - SheetY), true);
            for (int i = 0; i < tabs.Length; i++)
            {
                bool on = Tabs[i] == current;
                var r = tabs[i];
                if (on) r = new Rectangle(r.X, r.Y - 3, r.Width, r.Height + 4);   // in front: taller, and open towards the page
                using (var b = new SolidBrush(on ? Theme.Bg : Theme.TabBg)) g.FillRectangle(b, r.X, r.Y, r.Width, r.Height - (on ? 0 : 1));
                using (var p = new Pen(Theme.Light)) { g.DrawLine(p, r.X, r.Y, r.X, r.Bottom - (on ? 2 : 2)); g.DrawLine(p, r.X, r.Y, r.Right - 2, r.Y); }
                using (var p = new Pen(Theme.Shade)) g.DrawLine(p, r.Right - 1, r.Y, r.Right - 1, r.Bottom - (on ? 3 : 2));
                Theme.Draw(g, Title(Tabs[i]), Font, new Rectangle(r.X, tabs[i].Y + 1, r.Width, 23), on ? Theme.Sel : i == hotTab ? Color.White : Theme.Muted, TextFormatFlags.HorizontalCenter);
            }

            int y = Height - StatusH, x = SheetX + 2;
            if (led != Color.Empty) { Theme.Led(g, x, y + 12, 8, led); x += 18; }
            int userW = Theme.Width(user, Font), max = Width - SheetX - 14 - userW - x;
            int songW = Math.Min(Theme.Width(song, Font) + 1, max - (note != "" ? Theme.Width(note, Font) + 10 : 0));
            Theme.Draw(g, song, Font, new Rectangle(x, y, songW, StatusH), Theme.Text);
            Theme.Draw(g, note, Font, new Rectangle(x + songW + 9, y, max - songW - 9, StatusH), Theme.Muted);
            Theme.Draw(g, user, Font, new Rectangle(Width - SheetX - userW - 3, y, userW + 2, StatusH), Theme.Muted);
        }

        // Esc closes, Ctrl+Tab / Ctrl+Shift+Tab go through the tabs
        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab))
            {
                int i = Array.IndexOf(Tabs, current), step = (keyData & Keys.Shift) != 0 ? Tabs.Length - 1 : 1;
                ShowTab(Tabs[(Math.Max(0, i) + step) % Tabs.Length]);
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    // ================================================================ settings
    class SettingsForm : AppPage
    {
        readonly Settings st;
        readonly CrtBox account = new CrtBox();
        readonly VButton accountBtn, applyBtn, idBtn;
        readonly VCheck discordOn, uploadOn, msOn, artistMsOn, startup, updatesOn;
        readonly StepRow total, artist;
        string discordId;
        readonly VButton updateBtn = new VButton("Check now");
        readonly PageText updateText;
        bool checkingUpdate;

        static readonly CultureInfo En = CultureInfo.InvariantCulture;

        public SettingsForm(Settings settings, Icon icon)
        {
            st = settings; Icon = icon; discordId = st.DiscordClientId;
            const int col = 371, rx = Wd - col, inn = 5;

            // ---- left: accounts
            Group("Last.fm", null, 0, 0, col);
            account.Content = DrawAccount;
            Put(account, inn, 30, col - inn * 2, 48);
            accountBtn = Put(new VButton(""), inn, 94);
            accountBtn.Click += (s, e) => { using (var d = new AccountDialog(st, Icon)) d.ShowDialog(FindForm()); RefreshAccount(); };

            Group("Discord", null, 0, 146, col);
            discordOn = Put(new VCheck("Show what I'm playing", st.DiscordEnabled, " "), inn, 175);
            idBtn = Put(new VButton(""), inn + 25, 222);
            idBtn.Click += (s, e) =>
            {
                using (var d = new DiscordDialog(discordId, Icon))
                    if (d.ShowDialog(FindForm()) == DialogResult.OK && d.Id != discordId) { discordId = d.Id; Changed(); DiscordHint(); }
            };
            uploadOn = Put(new VCheck("Upload covers Discord can't find", st.UploadCovers, "To catbox.moe, as a public link"), inn, 264);

            // ---- right: milestones, system
            Group("Milestones", null, rx, 0, col);
            msOn = Put(new VCheck("Notify me about scrobble milestones", st.MilestonesEnabled, " "), rx + inn, 29);
            total = new StepRow(this, new long[] { 1000, 2500, 5000, 10000, 25000, 50000, 100000 }, st.MilestoneEvery, 100, rx + inn + 25, 76, col - inn * 2 - 25);
            artistMsOn = Put(new VCheck("Notify me about artist milestones", st.ArtistMilestonesEnabled, " "), rx + inn, 116);
            artist = new StepRow(this, new long[] { 50, 100, 250, 500, 1000, 2500, 5000 }, st.ArtistMilestoneEvery, 10, rx + inn + 25, 163, col - inn * 2 - 25);

            Group("System", null, rx, 212, col);
            startup = Put(new VCheck("Start with Windows", Startup.IsEnabled), rx + inn, 241);
            updatesOn = Put(new VCheck("Check for updates when the app starts", st.CheckUpdates), rx + inn, 274);
            Put(updateBtn, rx + inn + 25, 308);
            updateText = Say("", rx + inn + 25 + 104, 312, col - inn - 25 - 104, Theme.Muted);
            updateBtn.Click += (s, e) =>
            {
                if (Updater.Available) { if (Updater.InstallRequested != null) Updater.InstallRequested(); updateText.Text = "Updating, the app restarts by itself"; return; }
                CheckUpdatesNow();
            };
            ShowUpdateState(null);

            // ---- OK, Cancel, Apply
            const int by = 408;
            applyBtn = Put(new VButton("Apply", 84), Wd - 84, by);
            var cancel = Put(new VButton("Cancel", 84), Wd - 176, by);
            var ok = Put(new VButton("OK", 84), Wd - 268, by);
            applyBtn.Enabled = false;
            applyBtn.Click += (s, e) => Save();
            cancel.Click += (s, e) => CloseWindow();
            ok.Click += (s, e) => { Save(); CloseWindow(); };
            AcceptButton = ok;
            ClientSize = new Size(Wd, by + 26);

            foreach (var c in new[] { discordOn, uploadOn, msOn, artistMsOn, startup, updatesOn }) c.CheckedChanged += (s, e) => Changed();
            total.Changed += () => { Hints(); Changed(); };
            artist.Changed += () => { Hints(); Changed(); };
            discordOn.CheckedChanged += (s, e) => DiscordHint();
            Hints();
            RefreshAccount();
            DiscordHint();
            // the login and Discord can change while this is open
            live.Tick += (s, e) => { if (Visible) { if (shownProblem != Login.Problem) RefreshAccount(); DiscordHint(); } };
            live.Start();
            FormClosed += (s, e) => live.Dispose();
        }

        readonly System.Windows.Forms.Timer live = new System.Windows.Forms.Timer { Interval = 2000 };
        string shownProblem = "", shownHint;

        public override void TabShown() { RefreshAccount(); DiscordHint(); }

        // what's going on with Discord, under its checkbox
        void DiscordHint()
        {
            string s = DiscordPresence.StatusText;
            bool warn = discordOn.Checked && discordId == "";
            string hint = discordId == "" ? (warn ? "Needs an app ID first, nothing shows without it" : "Needs an app ID (free, see the readme)")
                : !discordOn.Checked || !st.DiscordEnabled || discordId != st.DiscordClientId ? "Uses your own app ID"
                : s.StartsWith("rejected") ? "Discord doesn't know this app ID, check it"
                : s.StartsWith("error") ? "Discord refused the last update, see the log"
                : s == "Discord app not found" ? "Discord isn't running on this PC"
                : s.StartsWith("connected") || s.StartsWith("showing") ? "Connected to Discord" : "Uses your own app ID";
            if (hint == shownHint) return;
            shownHint = hint;
            discordOn.SubColor = warn || s.StartsWith("rejected") && hint.StartsWith("Discord doesn't") ? Theme.Warn : Theme.Muted;
            discordOn.Sub = hint;
            idBtn.Caption(discordId == "" ? "Enter app ID..." : "Change app ID...");
        }

        void Changed() { applyBtn.Enabled = true; }

        // slider, with the number next to it on a little screen: any number can be typed there too
        class StepRow
        {
            readonly VSlider slider;
            readonly LcdInput box;
            readonly long least;
            const long Most = 1000000;
            long value, settled;   // settled: before the typing started
            bool busy;
            public event Action Changed;
            public long Value { get { return Math.Max(least, value); } }

            public StepRow(SettingsForm f, long[] steps, long start, long min, int x, int y, int w)
            {
                value = settled = start; least = min;
                slider = f.Put(new VSlider(steps, start), x, y, w - 88, 24);
                box = f.Put(new LcdInput(start.ToString("N0", En)), x + w - 74, y - 3, 74, 23);   // room for 100,000
                box.Box.TextAlign = HorizontalAlignment.Center;
                box.Box.MaxLength = 9;
                slider.Moved += () => { value = settled = slider.Value; Show(); Raise(); };
                box.Box.TextChanged += (s, e) =>
                {
                    long v;
                    if (busy || !Read(box.Box.Text, out v)) return;
                    value = Math.Min(Most, v); slider.Value = Value; Raise();
                };
                box.Box.LostFocus += (s, e) => Settle();
            }

            // 5000, 5,000, 5.000 and 5 000 are numbers; -5, 1.5 and 1e3 aren't
            static bool Read(string s, out long v)
            {
                v = 0;
                s = s.Trim();
                return System.Text.RegularExpressions.Regex.IsMatch(s, @"^([0-9]+|[0-9]{1,3}([., '\u00A0\u202F][0-9]{3})+)$")
                    && long.TryParse(new string(s.Where(c => c >= '0' && c <= '9').ToArray()), out v) && v > 0;
            }

            void Show() { busy = true; box.Box.Text = value.ToString("N0", En); busy = false; }

            // Done typing: what the box shows is what counts. If that isn't a number, it's the one from before.
            public void Settle()
            {
                long v, was = value;
                value = Read(box.Box.Text, out v) ? Math.Max(least, Math.Min(Most, v)) : settled;
                settled = value; slider.Value = value; Show();
                if (value != was) Raise();
            }
            void Raise() { if (Changed != null) Changed(); }
        }

        void Hints()
        {
            long every = total.Value, a = artist.Value;
            if (LastFmPro.Needed)
            {
                long n = LocalPlays.All().Count;
                msOn.Sub = n.ToString("N0", En) + " so far on this PC, next at " + ((n / every + 1) * every).ToString("N0", En);
            }
            else msOn.Sub = st.LastMilestone >= 0 ? "All your scrobbles, next at " + ((st.LastMilestone / every + 1) * every).ToString("N0", En) : "All your scrobbles";
            artistMsOn.Sub = "At " + a.ToString("N0", En) + ", " + (a * 2).ToString("N0", En) + ", " + (a * 3).ToString("N0", En) + " and so on" + (LastFmPro.Needed ? ", on this PC" : "");
        }

        void DrawAccount(CrtG g)
        {
            bool ok = st.SessionKey != "" && Login.Problem == "";
            g.Fill(new Rectangle(16, 20, 8, 8), ok ? Crt.Ph : Crt.Red);
            if (!ok) { g.Text(st.SessionKey == "" ? "not connected yet" : "last.fm rejected the " + (Login.Problem == "key" ? "api key" : "login"), 36, 13, Crt.Red); return; }
            g.Text("connected as", 36, 13, Crt.Ph);
            g.Text(Crt.Fit(st.UserName, account.Width - 160), 36 + Crt.Width("connected as "), 13, Crt.Hi);
        }

        void RefreshAccount() { shownProblem = Login.Problem; account.Redraw(); accountBtn.Caption(st.SessionKey != "" && shownProblem == "" ? "Change account or key..." : "Connect to Last.fm..."); }

        void Save()
        {
            total.Settle(); artist.Settle();
            Milestones.StartOver(st, msOn.Checked && (!st.MilestonesEnabled || st.MilestoneEvery != total.Value), artistMsOn.Checked && !st.ArtistMilestonesEnabled);
            st.DiscordEnabled = discordOn.Checked;
            st.UploadCovers = uploadOn.Checked;
            st.DiscordClientId = discordId;
            st.MilestonesEnabled = msOn.Checked;
            st.ArtistMilestonesEnabled = artistMsOn.Checked;
            st.MilestoneEvery = total.Value;
            st.ArtistMilestoneEvery = artist.Value;
            st.CheckUpdates = updatesOn.Checked;
            st.Save();
            if (Startup.IsEnabled != startup.Checked) Startup.Set(startup.Checked);
            applyBtn.Enabled = false;
            Hints(); DiscordHint();
        }

        void ShowUpdateState(string message)
        {
            bool newer = Updater.Available;
            updateBtn.Caption(newer ? "Update to " + Updater.LatestVersion : "Check now", 92);
            updateBtn.Accent = newer ? Theme.Warn : Theme.Text;
            updateText.Text = message ?? (newer ? "You have version " + Program.Version : Updater.LatestTag != null ? "Up to date, version " + Program.Version : "You have version " + Program.Version);
            updateText.Color = message != null ? Theme.Warn : Theme.Muted;
        }

        void CheckUpdatesNow()
        {
            if (checkingUpdate) return;
            checkingUpdate = true;
            updateBtn.Enabled = false;
            updateText.Text = "Checking GitHub..."; updateText.Color = Theme.Muted;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string error = null;
                try { Updater.Check(); }
                catch (Exception ex) { error = "Couldn't reach GitHub"; Log.Write("Update check failed: " + ex.Message); }
                if (error == null && Updater.Changed != null) Updater.Changed();   // the tray menu shows "Update to ..." too
                try { BeginInvoke((Action)(() => { checkingUpdate = false; updateBtn.Enabled = true; ShowUpdateState(error); })); } catch { }
            });
        }

        public static void OpenUrl(string url) { try { Process.Start(url); } catch { } }
    }

    // a small window with a few fields
    class VDialog : VWindow
    {
        protected const int Wd = 420, X = 18;
        readonly List<PageText> texts = new List<PageText>();
        public VDialog(string title, Icon icon) : base(false)
        {
            Text = title; Icon = icon; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
        }
        protected PageText Say(string t, int y, Color c) { var p = new PageText(this, t, new Rectangle(X, y, Wd - X * 2, 17), c, TextFormatFlags.Left); texts.Add(p); return p; }
        protected T Put<T>(T c, int x, int y, int w, int h) where T : Control { c.SetBounds(x, y, w, h); Controls.Add(c); return c; }
        protected T Put<T>(T c, int x, int y) where T : Control { c.Location = new Point(x, y); Controls.Add(c); return c; }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); foreach (var t in texts) Theme.Draw(e.Graphics, t.Text, Font, t.R, t.Color, t.Align); }
        protected override bool ProcessCmdKey(ref Message msg, Keys k) { if (k == Keys.Escape) { Close(); return true; } return base.ProcessCmdKey(ref msg, k); }
    }

    // API key, secret and the two steps of logging in
    class AccountDialog : VDialog
    {
        readonly Settings st;
        readonly LcdInput key, secret;
        readonly CrtBox screen = new CrtBox();
        readonly VButton connect, finish;
        string token, message; Color color;

        public AccountDialog(Settings settings, Icon icon) : base("Last.fm account", icon)
        {
            st = settings;
            Say("API key", 44, Theme.Text);
            key = Put(new LcdInput(st.ApiKey), X, 64, Wd - X * 2, 28);
            Say("Shared secret", 104, Theme.Text);
            secret = Put(new LcdInput(st.ApiSecret, true), X, 124, Wd - X * 2, 28);
            var get = Put(new VButton("Get an API key"), X, 164);
            get.Click += (s, e) => SettingsForm.OpenUrl("https://www.last.fm/api/account/create");

            screen.Content = g => { int y = 12; var glue = new List<string>(); var parts = Crt.Wrap(message, screen.Width - 32, 1, glue); for (int i = 0; i < parts.Count; i++) { g.Text(parts[i], 16, y, color, 1, Crt.LineH, glue[i]); y += Crt.LineH; } };
            Put(screen, X, 206, Wd - X * 2, 68);
            bool ok = st.SessionKey != "" && Login.Problem == "";
            Tell(ok ? "connected as " + st.UserName : st.SessionKey != "" ? "last.fm rejected the " + (Login.Problem == "key" ? "api key" : "login") + ". press 1 to connect again" : "paste your key and secret, then press 1", ok ? Crt.Ph : st.SessionKey != "" ? Crt.Red : Crt.Dim);

            connect = Put(new VButton("1. Connect"), X, 290);
            finish = Put(new VButton("2. I've allowed access"), X + connect.Width + 8, 290);
            finish.Enabled = false;
            var close = Put(new VButton("Close", 84), Wd - X - 84, 290);
            connect.Click += (s, e) => Connect();
            finish.Click += (s, e) => Finish();
            close.Click += (s, e) => Close();
            ClientSize = new Size(Wd, 334);
        }

        void Tell(string text, Color c) { message = text; color = c; screen.Redraw(); }

        // Asks Last.fm in the background; 'done' runs back in this window when it worked.
        void Ask(bool canFinish, Action ask, Action done)
        {
            connect.Enabled = finish.Enabled = false;
            Tell("asking last.fm...", Crt.Dim);
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Exception error = null;
                try { ask(); } catch (Exception ex) { error = ex; }
                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        connect.Enabled = true;
                        finish.Enabled = canFinish;
                        if (error == null) done(); else Tell(Texts.Why(error), Crt.Red);
                    }));
                }
                catch { }   // closed meanwhile
            });
        }

        // The key is only saved once Last.fm has accepted it (in Finish): until then the old login keeps working.
        string newKey = "", newSecret = "";

        void Connect()
        {
            string k = key.Box.Text.Trim(), s = secret.Box.Text.Trim();
            if (k == "" || s == "") { Tell("enter your api key and shared secret first", Crt.Amber); return; }
            var api = new LastFm(k, s);
            string got = null;
            Ask(false, () => got = api.GetToken(), () =>
            {
                token = got; newKey = k; newSecret = s;
                SettingsForm.OpenUrl(api.AuthUrl(token));
                finish.Enabled = true;
                Tell("click \"yes, allow access\" in your browser, then press 2", Crt.Amber);
            });
        }

        void Finish()
        {
            string sk = null, user = null, k = newKey, s = newSecret, t = token;
            Ask(true, () => new LastFm(k, s).GetSession(t, out sk, out user), () =>
            {
                finish.Enabled = false;
                if (k != st.ApiKey) LastFmPro.NewKey();
                if (user != st.UserName) Milestones.StartOver(st, true, true);   // another account, another count
                st.ApiKey = k; st.ApiSecret = s; st.SessionKey = sk; st.UserName = user;
                bool saved = st.Save();
                Login.Problem = "";
                if (Login.Renewed != null) Login.Renewed();
                Log.Write("Connected as " + user);
                Tell("connected as " + user + (saved ? "" : ", but it couldn't be saved"), saved ? Crt.Hi : Crt.Amber);
            });
        }
    }

    class DiscordDialog : VDialog
    {
        readonly LcdInput box;
        public string Id { get { return box.Box.Text.Trim(); } }

        public DiscordDialog(string id, Icon icon) : base("Discord app", icon)
        {
            Say("Application ID", 44, Theme.Text);
            box = Put(new LcdInput(id), X, 64, Wd - X * 2, 28);
            Say("Create an app on Discord's developer page, name it", 104, Theme.Muted);
            Say("\"Apple Music\" and paste its application ID above.", 122, Theme.Muted);
            var open = Put(new VButton("Open the developer page"), X, 158);
            open.Click += (s, e) => SettingsForm.OpenUrl("https://discord.com/developers/applications");
            var ok = Put(new VButton("OK", 84), Wd - X - 176, 158);
            var cancel = Put(new VButton("Cancel", 84), Wd - X - 84, 158);
            ok.Click += (s, e) => { DialogResult = DialogResult.OK; Close(); };
            cancel.Click += (s, e) => Close();
            AcceptButton = ok;
            ClientSize = new Size(Wd, 202);
        }
    }

    // ================================================================ about
    class AboutForm : AppPage
    {
        readonly CrtBox head = new CrtBox();
        readonly VScroll newsBar = new VScroll();
        readonly System.Windows.Forms.Timer beam = new System.Windows.Forms.Timer { Interval = 33 };
        DateTime beamStart;
        double light = -1;
        string plays = "...";
        const int SignX = 14, SignY = 10, InfoX = SignX + Sign.Cols * PixelFont.W + 26;

        // a beam of light runs across the sign, once each time the tab is opened
        public override void TabShown() { beamStart = DateTime.UtcNow; beam.Start(); }
        protected override void Wheel(int delta) { newsBar.Wheel(delta); }

        void Beam()
        {
            double t = (DateTime.UtcNow - beamStart).TotalMilliseconds / 1300 - .15;
            if (t >= 1 || !Visible) { beam.Stop(); t = -1; }
            light = t;
            head.Redraw(new Rectangle(SignX, SignY, Sign.Cols * PixelFont.W, Sign.Rows.Length * Sign.RowH));
        }

        void DrawHead(CrtG g, Settings st)
        {
            for (int i = 0; i < Sign.Rows.Length; i++) g.Text(Sign.Rows[i], SignX, SignY + i * Sign.RowH, Crt.Hi, 1, Sign.RowH, null, true, Sign.Colors(i, light));

            int right = head.Width - 20, y = SignY + 6 * Sign.RowH;
            g.Text("V's Last.fm Scrobbler", InfoX, y, Crt.Hi, 1, Sign.RowH);
            g.Text("apple music & itunes to last.fm", InfoX, y + 2 * Sign.RowH, Crt.Dim, 1, Sign.RowH);
            string[] k = { "version", "user", "plays", "made by" };
            string[] v = { Program.Version + (Updater.Available ? ", " + Updater.LatestVersion + " is out" : ""), st.UserName != "" ? st.UserName : "not connected", plays, "Vista, 2026" };
            for (int i = 0; i < 4; i++)
            {
                y = SignY + (10 + i * 2) * Sign.RowH;   // on the rows of the sign, so copied text lines up too
                string value = Crt.Fit(v[i], right - InfoX - 90);
                int vx = right - Crt.Width(value);
                g.Text(k[i], InfoX, y, Crt.Dim, 1, Sign.RowH);
                g.Dots(InfoX + Crt.Width(k[i]) + 8, vx - 8, y + 12);
                g.Text(value, vx, y, i == 0 && Updater.Available ? Crt.Amber : i == 1 && st.UserName == "" ? Crt.Red : Crt.Hi, 1, Sign.RowH);
            }
        }

        public AboutForm(Settings st, Icon icon)
        {
            Icon = icon;
            head.Content = g => DrawHead(g, st);
            const int headH = SignY * 2 + 22 * Sign.RowH + 2;   // the sign has 22 rows
            Put(head, 0, 0, Wd, headH);
            beam.Tick += (s, e) => Beam();
            FormClosed += (s, e) => { beam.Dispose(); newsBar.Dispose(); };

            int y = headH + 12;
            Group("What's new in " + Program.Version, null, 0, y, Wd);
            y += 22;
            var lines = new List<string>(); var glue = new List<string>();   // glue: null = a new note starts
            foreach (var n in PatchNotes.Lines) { int first = glue.Count; lines.AddRange(Crt.Wrap(n, Wd - 60, 1, glue)); glue[first] = null; }
            var news = new CrtBox();
            news.Content = g =>
            {
                int ty = 12 - newsBar.Pos;
                for (int i = 0; i < lines.Count; i++)
                {
                    if (i > 0 && glue[i] == null) ty += 5;
                    if (glue[i] == null) g.Text("+", 17, ty, Crt.Hi);
                    g.Text(lines[i], 38, ty, Crt.Ph, 1, Crt.LineH, glue[i]);
                    ty += Crt.LineH;
                }
            };
            int h = 24 + lines.Count * Crt.LineH + (PatchNotes.Lines.Length - 1) * 5;
            // on a small screen the notes scroll, so the buttons below stay reachable
            int shown = Math.Max(90, Math.Min(h, AppWindow.PageRoom - y - 16 - 26));
            if (shown < h)
            {
                Put(news, 0, y, Wd - 17, shown);
                Put(newsBar, Wd - 17, y, 17, shown);
                newsBar.Step = 9;
                newsBar.Set(h, shown, 0);
                news.Bar = newsBar;
                newsBar.Moved += () => news.Redraw();
            }
            else Put(news, 0, y, Wd, h);
            y += shown + 16;

            int x2 = 0;
            foreach (var b in new[] { Tuple.Create("Last.fm profile", ProfileUrl(st, "")), Tuple.Create("App folder", Settings.AppDir), Tuple.Create("Readme", Path.Combine(Settings.AppDir, "README.txt")), Tuple.Create("Releases on GitHub", Updater.RepoUrl + "/releases") })
            {
                string target = b.Item2;
                var btn = Put(new VButton(b.Item1), x2, y);
                btn.Click += (s, e) => SettingsForm.OpenUrl(target);
                x2 += btn.Width + 8;
            }
            ClientSize = new Size(Wd, y + 26);

            if (!st.IsConfigured || st.UserName == "") { plays = "-"; return; }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string text;
                try { text = new LastFm(st.ApiKey, st.ApiSecret).GetPlayCount(st.UserName).ToString("N0", CultureInfo.InvariantCulture); }
                catch (Exception ex)
                {
                    var le = ex as LastFmException;
                    text = le != null && le.Code == LastFmPro.Code ? LocalPlays.All().Count.ToString("N0", CultureInfo.InvariantCulture) + " from this pc" : "couldn't reach last.fm";
                }
                plays = text;
                try { BeginInvoke((Action)(() => head.Redraw())); } catch { }
            });
        }
    }

    // ================================================================ tray menu
    // The menu itself. Windows makes it as wide as its longest text; MaxItemSize is where it asks for that width
    // (for the menu and for each row), so this is the place to say how narrow it may get.
    class TrayMenu : ContextMenuStrip
    {
        const int MinWidth = 236;
        protected override Size MaxItemSize { get { var s = base.MaxItemSize; return new Size(Math.Max(MinWidth, s.Width), s.Height); } }
    }

    // The first row: a small screen with what's playing. Lines that don't fit scroll while the menu is open.
    class SongItem : ToolStripMenuItem
    {
        const int RowH = 64;
        readonly System.Windows.Forms.Timer scroll = new System.Windows.Forms.Timer { Interval = 30 };
        string line1 = "", line2 = "";   // line2 = the artist, or empty
        Color color = Crt.Ph;
        int step;
        bool overflows;                  // set while drawing
        Bitmap screen;                   // kept until something on it changes
        Crt.Backdrop back;
        bool stale = true;

        public SongItem()
        {
            Enabled = false;             // nothing to click
            scroll.Tick += (s, e) => { if (overflows) { step++; Changed(); } };
        }

        public void Say(string first, string second, Color c)
        {
            if (first == line1 && second == line2 && c == color) return;
            line1 = first; line2 = second; color = c; step = 0;
            AccessibleName = second == "" ? first : second + " - " + first;
            Changed();
        }

        void Changed() { stale = true; Invalidate(); }

        public void Opened() { step = 0; Changed(); scroll.Start(); }
        public void Closed() { scroll.Stop(); if (screen != null) { screen.Dispose(); screen = null; } }

        public override Size GetPreferredSize(Size constrainingSize) { return new Size(base.GetPreferredSize(constrainingSize).Width, RowH); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var r = new Rectangle(5, 4, Width - 10, Height - 8);
            if (r.Width < 30 || r.Height < 10) return;
            if (screen == null || screen.Width != r.Width || screen.Height != r.Height)
            {
                if (screen != null) screen.Dispose();
                screen = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb);
                back = new Crt.Backdrop(r.Width, r.Height, false);
                stale = true;
            }
            if (stale)
            {
                stale = false; overflows = false;
                Crt.Render(screen, back, new Rectangle(0, 0, r.Width, r.Height), c =>
                {
                    int y = (r.Height - Crt.LineH * (line2 == "" ? 1 : 2)) / 2;
                    c.Within(new Rectangle(6, 0, r.Width - 12, r.Height), () =>
                    {
                        Line(c, line1, y, r.Width, line2 == "" ? color : Crt.Hi);
                        if (line2 != "") Line(c, line2, y + Crt.LineH, r.Width, Crt.Dim);
                    });
                });
            }
            e.Graphics.DrawImage(screen, r, new Rectangle(0, 0, r.Width, r.Height), GraphicsUnit.Pixel);
            Theme.Edge(e.Graphics, r, false);
        }

        // too long: stands still for a moment, runs through once, and starts again
        void Line(CrtG c, string s, int y, int width, Color col)
        {
            int w = Crt.Width(s);
            if (w <= width - 24) { c.Text(s, 12, y, col); return; }
            overflows = true;
            int cycle = w + 40, off = Math.Max(0, step % (cycle + 60) - 60);
            c.Text(s, 12 - off, y, col);
            c.Text(s, 12 - off + cycle, y, col);
        }

        protected override void Dispose(bool disposing) { if (disposing) { Closed(); scroll.Dispose(); } base.Dispose(disposing); }
    }

    class VMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground { get { return Theme.Bg; } }
        public override Color MenuBorder { get { return Theme.Shade; } }
        public override Color ImageMarginGradientBegin { get { return Theme.Bg; } }
        public override Color ImageMarginGradientMiddle { get { return Theme.Bg; } }
        public override Color ImageMarginGradientEnd { get { return Theme.Bg; } }
    }

    class VMenuRenderer : ToolStripProfessionalRenderer
    {
        public VMenuRenderer() : base(new VMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e) { Theme.Edge(e.Graphics, new Rectangle(Point.Empty, e.ToolStrip.Size), true); }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            using (var b = new SolidBrush(Theme.SelBg)) e.Graphics.FillRectangle(b, 0, 0, e.Item.Width, e.Item.Height);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            bool hot = e.Item.Selected && e.Item.Enabled;
            Theme.Draw(e.Graphics, e.Item.Text, e.TextFont, new Rectangle(15, 0, e.Item.Width - 20, e.Item.Height), !e.Item.Enabled ? Theme.Off : hot ? Theme.SelText : (e.Item.Tag as string) == "update" ? Theme.Warn : Theme.Text);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e) { Theme.Groove(e.Graphics, 8, e.Item.Width - 9, e.Item.Height / 2 - 1); }
    }

    // ================================================================ hover popup (replaces the plain Windows tooltip)
    // Shown when the mouse rests on the tray icon: cover, song, level meter and progress on a small screen.
    // The icon's own tooltip text is left empty so Windows doesn't show its grey one too.
    class TrayHoverCard : Form
    {
        readonly NotifyIcon tray;
        readonly System.Windows.Forms.Timer showDelay = new System.Windows.Forms.Timer { Interval = 450 };
        readonly System.Windows.Forms.Timer watch = new System.Windows.Forms.Timer { Interval = 100 };
        // level meter + progress: ~30 frames a second, only while the popup is open and a song plays
        readonly System.Windows.Forms.Timer anim = new System.Windows.Forms.Timer { Interval = 33 };
        readonly CrtBox screen = new CrtBox(false);
        Point lastMove;
        DateTime lastMoveAt;
        Rectangle iconRect;          // where the icon is on screen; empty when Windows won't say
        bool armed;
        string status = "";
        Color dot = Color.Empty;
        Track playing;               // what's playing (null when nothing is)
        bool isPlayingState;         // the app's state is "playing" (not paused / offline / logged out)
        public Func<bool> Suppressed;   // true while the tray menu is open
        public Func<PlaybackInfo> Progress;   // where the song is (set by the tray app)

        // meter under the cover: 2 x 13 blocks, whole pixels, so both rows are exactly the same size
        const int Rim = 7, In = 14, CoverSz = 103, SegW = 7, SegGap = 1, SegH = 5, RowGap = 2, W = 404;
        static readonly Color[] SegOn = { Color.FromArgb(92, 255, 157), Color.FromArgb(255, 230, 92), Color.FromArgb(255, 106, 88) };
        static readonly Color[] SegOff = { Color.FromArgb(8, 27, 16), Color.FromArgb(34, 28, 6), Color.FromArgb(40, 14, 10) };
        const int BlockCount = 30;
        List<string> title = new List<string>(), statusLines = new List<string>();
        Rectangle rMeter, rBar;
        bool showRow, hasProgress;
        int litL, litR, today;
        string progressKey = "";

        public TrayHoverCard(NotifyIcon icon)
        {
            tray = icon;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Theme.Bg;
            DoubleBuffered = true;
            Size = new Size(W, 60);
            screen.Content = DrawScreen;
            Controls.Add(screen);

            tray.MouseMove += (s, e) => IconMoved();
            Covers.Ready += CoverArrived;
            tray.MouseDown += (s, e) => HideCard();
            showDelay.Tick += (s, e) =>
            {
                showDelay.Stop();
                if (StillOverIcon() && !IsSuppressed()) ShowCard(); else HideCard();
            };
            watch.Tick += (s, e) => { if (!StillOverIcon() || IsSuppressed()) HideCard(); };
            anim.Tick += (s, e) => AnimTick();
        }

        // never takes focus away from what you're doing
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x80 | 0x08000000 | 0x8;   // WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST
                return cp;
            }
        }

        bool IsSuppressed() { return Suppressed != null && Suppressed(); }

        // text = the status line; nowPlaying = the song (or null); playingState = the app is happily playing
        public void SetStatus(string text, Color dotColor, Track nowPlaying, bool playingState)
        {
            text = text ?? "";
            bool sameSong = (nowPlaying == null && playing == null)
                || (nowPlaying != null && playing != null && nowPlaying.Id == playing.Id && nowPlaying.ToString() == playing.ToString() && nowPlaying.Album == playing.Album);
            if (text == status && dotColor == dot && sameSong && playingState == isPlayingState) return;
            status = text; dot = dotColor; isPlayingState = playingState;
            playing = nowPlaying == null ? null : new Track { Artist = nowPlaying.Artist, Name = nowPlaying.Name, Album = nowPlaying.Album, Id = nowPlaying.Id };
            if (playing != null) { playing.Normalize(); Covers.ThumbFor(playing); }   // starts fetching the cover so it's ready on hover
            if (Visible) { Relayout(); Place(); UpdateAnim(); }
        }

        // a cover finished downloading (background thread)
        void CoverArrived()
        {
            if (playing == null || !IsHandleCreated) return;
            try { BeginInvoke((Action)(() => { if (Visible) screen.Redraw(); })); } catch { }
        }

        void IconMoved()
        {
            // Windows sometimes sends the icon a mouse-move while the cursor is somewhere else entirely.
            // Only a cursor that's really on the taskbar (or the hidden-icons flyout) counts.
            if (!InTrayArea(Cursor.Position)) return;
            lastMove = Cursor.Position;
            lastMoveAt = DateTime.UtcNow;
            if (Visible || armed || IsSuppressed()) return;
            armed = true;
            iconRect = FindIconRect();
            showDelay.Start();
            watch.Start();
        }

        bool StillOverIcon()
        {
            var p = Cursor.Position;
            if (!InTrayArea(p)) return false;
            if (!iconRect.IsEmpty) { var r = iconRect; r.Inflate(1, 1); return r.Contains(p); }
            // Windows didn't say where the icon is: it sends mouse-move events while the cursor is over it,
            // so "hasn't moved since the last one" or "moved very recently" means it's still there
            return p == lastMove || (DateTime.UtcNow - lastMoveAt).TotalMilliseconds < 200;
        }

        void ShowCard()
        {
            Relayout();
            Place();
            if (!Visible) Show();
            UpdateAnim();
        }

        public void HideCard()
        {
            showDelay.Stop(); watch.Stop(); armed = false;
            StopAnim();
            if (Visible) Hide();
        }

        void UpdateAnim()
        {
            if (Visible && showRow) { if (!anim.Enabled) anim.Start(); }
            else StopAnim();
        }

        void StopAnim()
        {
            anim.Stop();
            AudioMeter.Release();
            litL = litR = 0;
        }

        // the progress snapshot, if it belongs to the song on the card and the length is known
        PlaybackInfo CurrentInfo()
        {
            var i = Progress != null ? Progress() : null;
            return i != null && playing != null && i.TrackId == playing.Id && i.Length > 0 ? i : null;
        }

        static double PosOf(PlaybackInfo i) { return Math.Max(0, Math.Min(i.Length, i.Pos + (DateTime.UtcNow - i.At).TotalSeconds)); }

        static string Clock(double sec) { int s = (int)Math.Max(0, sec); return (s / 60) + ":" + (s % 60).ToString("00"); }

        void AnimTick()
        {
            if (!Visible || !showRow) { StopAnim(); return; }

            // meter: jumps up at once, falls one block per frame (smooth, like an LED meter)
            float l, r;
            int nl = 0, nr = 0;
            if (AudioMeter.Read(out l, out r)) { nl = AudioMeter.Lit(l); nr = AudioMeter.Lit(r); }
            nl = Math.Max(nl, litL - 1); nr = Math.Max(nr, litR - 1);
            if (nl != litL || nr != litR)
            {
                litL = nl; litR = nr;
                var m = rMeter; m.Inflate(12, 8);   // with the glow around it
                screen.Redraw(m);
            }

            // progress: appears once the length is known; redrawn only when a block or the text changes
            var info = CurrentInfo();
            if ((info != null) != hasProgress) { Relayout(); Place(); return; }
            if (info != null)
            {
                string key = KeyOf(info);
                if (key != progressKey) { progressKey = key; screen.Redraw(new Rectangle(rBar.X - 12, rBar.Y - 14, screen.Width - rBar.X + 12, screen.Height - rBar.Y + 14)); }
            }
        }

        static string KeyOf(PlaybackInfo i) { return (int)PosOf(i) + "|" + i.Length + "|" + i.Scrobbled + "|" + i.ScrobbleAt + "|" + i.Note; }

        // [cover]  Track name (up to two lines)
        // [cover]  Artist
        // [cover]  Album
        // [cover]  ########------ (progress, with a mark where the scrobble happens)
        // [meter]  scrobbled          2:29 / 4:00
        const int TextX = In + CoverSz + 14;
        int titleScale = 1;
        int TitleH { get { return titleScale == 2 ? 32 : 20; } }
        void Relayout()
        {
            int sw = W - Rim * 2, tw = sw - TextX - In, h;
            if (playing != null)
            {
                // short titles are written twice as big
                titleScale = Crt.Width(playing.Name, 2) <= tw ? 2 : 1;
                title = Crt.Wrap(playing.Name, tw, titleScale);
                if (title.Count > 2) title = new List<string> { title[0], Crt.Fit(string.Join(" ", title.Skip(1)), tw) };
                int textH = title.Count * TitleH + 3 + Crt.LineH + (playing.Album != "" ? Crt.LineH : 0);
                showRow = isPlayingState;
                hasProgress = showRow && CurrentInfo() != null;
                int full = CoverSz + 9 + SegH * 2 + RowGap;
                int rowsH = showRow ? Math.Max(full, textH + (hasProgress ? 14 + 8 + 5 + Crt.LineH - 4 : 0)) : Math.Max(CoverSz, textH);
                rMeter = new Rectangle(In, In + CoverSz + 9, CoverSz, SegH * 2 + RowGap);
                rBar = new Rectangle(TextX, In + rowsH - Crt.LineH - 9, tw, 8);
                h = In + rowsH + In;
                if (h < full + In * 2 && showRow) h = full + In * 2;
            }
            else { showRow = false; hasProgress = false; h = 10; }

            // the status line: always when nothing plays, otherwise only when something's off (paused, offline...)
            statusLines = new List<string>();
            if (playing == null || !isPlayingState)
            {
                today = playing == null ? LocalPlays.All().Count(p => p.Local.Date == DateTime.Today) : 0;
                statusLines = Crt.Wrap(status, sw - In * 2 - (today > 0 ? 90 : 0));
                h += statusLines.Count * Crt.LineH + (playing == null ? 12 : 4);
            }
            else today = 0;

            var info = hasProgress ? CurrentInfo() : null;
            progressKey = info != null ? KeyOf(info) : "";
            Size = new Size(W, h + Rim * 2);
            screen.SetBounds(Rim, Rim, sw, h);
            screen.Redraw();
        }

        void DrawScreen(CrtG g)
        {
            int sw = screen.Width, y = 11;
            if (playing != null)
            {
                g.Cover(Covers.ThumbFor(playing), playing.Artist, new Rectangle(In, In, CoverSz, CoverSz), 4);
                y = In - 1;
                foreach (var l in title) { g.Text(l, TextX, y, Crt.Hi, titleScale, TitleH); y += TitleH; }
                y += 3;
                g.Text(Crt.Fit(playing.Artist, sw - TextX - In), TextX, y, Crt.Ph); y += Crt.LineH;
                if (playing.Album != "") g.Text(Crt.Fit(playing.Album, sw - TextX - In), TextX, y, Crt.Dim);
                if (showRow) DrawRow(g);
                y = screen.Height - 12 - statusLines.Count * Crt.LineH;
            }
            var c = dot == Color.Empty || isPlayingState ? Crt.Ph : status.StartsWith("not connected") ? Crt.Red : status.StartsWith("offline") ? Crt.Amber : Crt.Dim;
            foreach (var l in statusLines) { g.Text(l, In, y, c); y += Crt.LineH; }
            if (today > 0) g.Right(today + " today", sw - In, 11, Crt.Dim);
        }

        void DrawRow(CrtG g)
        {
            for (int row = 0; row < 2; row++)
            {
                int lit = row == 0 ? litL : litR, yy = rMeter.Y + row * (SegH + RowGap);
                for (int i = 0; i < AudioMeter.Segments; i++)
                {
                    int zone = i < 9 ? 0 : i < 11 ? 1 : 2;
                    g.Fill(new Rectangle(rMeter.X + i * (SegW + SegGap), yy, SegW, SegH), i < lit ? SegOn[zone] : SegOff[zone]);
                }
            }

            var info = hasProgress ? CurrentInfo() : null;
            if (info == null) return;
            g.Blocks(rBar, BlockCount, PosOf(info) / info.Length);
            bool will = info.ScrobbleAt >= 0 && info.ScrobbleAt <= info.Length;
            if (will && !info.Scrobbled) g.Fill(new Rectangle(rBar.X + (int)Math.Round(rBar.Width * info.ScrobbleAt / info.Length) - 1, rBar.Y - 4, 2, rBar.Height + 8), Crt.Hi);
            int ty = rBar.Bottom + 4;
            string time = Clock(PosOf(info)) + " / " + Clock(info.Length);
            g.Right(time, rBar.Right, ty, Crt.Dim);
            string note = info.Scrobbled ? "scrobbled" : will ? "scrobbles at " + Clock(info.ScrobbleAt) : info.ScrobbleAt > info.Length ? "too late to scrobble" : info.Note;
            int room = rBar.Width - Crt.Width(time) - 8;
            if (will && !info.Scrobbled && Crt.Width(note) > room) note = "at " + Clock(info.ScrobbleAt);
            g.Text(Crt.Fit(note, room), rBar.X, ty, info.Scrobbled ? Crt.Ph : Crt.Dim);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Theme.Bg);
            Theme.Edge(e.Graphics, ClientRectangle, true);
        }

        // above the icon (taskbar at the bottom, or the hidden-icons flyout), below it for a top taskbar,
        // beside it for a side taskbar; always fully on screen
        void Place()
        {
            var a = !iconRect.IsEmpty ? iconRect : new Rectangle(lastMove.X - 8, lastMove.Y - 8, 16, 16);
            var wa = Screen.FromPoint(new Point(a.X + a.Width / 2, a.Y + a.Height / 2)).WorkingArea;
            int x = a.X + a.Width / 2 - Width / 2, y;
            if (a.Left >= wa.Right) { x = a.Left - Width - 8; y = a.Y + a.Height / 2 - Height / 2; }
            else if (a.Right <= wa.Left) { x = a.Right + 8; y = a.Y + a.Height / 2 - Height / 2; }
            else if (a.Bottom <= wa.Top) y = a.Bottom + 8;
            else y = a.Top - Height - 8;
            x = Math.Max(wa.Left + 4, Math.Min(x, wa.Right - Width - 4));
            y = Math.Max(wa.Top + 4, Math.Min(y, wa.Bottom - Height - 4));
            Location = new Point(x, y);
        }

        // ---- where Windows put the icon (Windows 7+). NotifyIcon keeps the window handle and id private.
        [StructLayout(LayoutKind.Sequential)]
        struct NOTIFYICONIDENTIFIER { public int cbSize; public IntPtr hWnd; public int uID; public Guid guidItem; }
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("shell32.dll")]
        static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT iconLocation);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr FindWindow(string className, string windowName);
        [DllImport("user32.dll")]
        static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hWnd);

        // the taskbar, and the flyout with the hidden icons (Windows 10, Windows 11)
        static readonly string[] TrayWindows = { "Shell_TrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" };

        static bool InTrayArea(Point p)
        {
            try
            {
                foreach (var cls in TrayWindows)
                {
                    var h = FindWindow(cls, null);
                    RECT r;
                    if (h != IntPtr.Zero && IsWindowVisible(h) && GetWindowRect(h, out r)
                        && Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom).Contains(p)) return true;
                }
                return false;
            }
            catch { return true; }   // can't tell: behave as before
        }

        Rectangle FindIconRect()
        {
            try
            {
                var bf = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                var wf = typeof(NotifyIcon).GetField("window", bf);
                var idf = typeof(NotifyIcon).GetField("id", bf);
                if (wf == null || idf == null) return Rectangle.Empty;
                var nw = wf.GetValue(tray) as NativeWindow;
                if (nw == null || nw.Handle == IntPtr.Zero) return Rectangle.Empty;
                var nid = new NOTIFYICONIDENTIFIER { cbSize = Marshal.SizeOf(typeof(NOTIFYICONIDENTIFIER)), hWnd = nw.Handle, uID = (int)idf.GetValue(tray) };
                RECT r;
                if (Shell_NotifyIconGetRect(ref nid, out r) != 0) return Rectangle.Empty;
                var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                // only trust it if the cursor really is inside (display scaling can put it in other units)
                var test = rect; test.Inflate(2, 2);
                return test.Contains(Cursor.Position) ? rect : Rectangle.Empty;
            }
            catch { return Rectangle.Empty; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { Covers.Ready -= CoverArrived; showDelay.Dispose(); watch.Dispose(); anim.Dispose(); }
            base.Dispose(disposing);
        }
    }

    // ================================================================ tray icon states
    enum TrayState { Idle, Playing, Paused, Offline, NotLoggedIn }

    static class TrayIcons
    {
        static readonly Dictionary<TrayState, Icon> cache = new Dictionary<TrayState, Icon>();

        // the app icon with a small status dot in the corner (matches the mockup)
        public static Icon For(TrayState state, Icon baseIcon)
        {
            Icon ic;
            if (cache.TryGetValue(state, out ic)) return ic;
            var size = SystemInformation.SmallIconSize;
            try
            {
                using (var src = new Icon(baseIcon, size)) using (var srcBmp = src.ToBitmap())
                using (var bmp = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        var attr = new ImageAttributes();
                        if (state == TrayState.Paused)
                            attr.SetColorMatrix(new ColorMatrix { Matrix33 = 0.55f });
                        else if (state == TrayState.NotLoggedIn)
                            attr.SetColorMatrix(new ColorMatrix(new[] {
                                new[] { .3f, .3f, .3f, 0, 0 }, new[] { .59f, .59f, .59f, 0, 0 }, new[] { .11f, .11f, .11f, 0, 0 },
                                new[] { 0f, 0, 0, 1, 0 }, new[] { 0f, 0, 0, 0, 1 } }));
                        g.DrawImage(srcBmp, new Rectangle(0, 0, size.Width, size.Height), 0, 0, srcBmp.Width, srcBmp.Height, GraphicsUnit.Pixel, attr);

                        Color? dot = null;
                        if (state == TrayState.Playing) dot = Color.FromArgb(35, 197, 82);
                        else if (state == TrayState.Paused) dot = Color.FromArgb(154, 160, 166);
                        else if (state == TrayState.Offline) dot = Color.FromArgb(255, 176, 32);
                        else if (state == TrayState.NotLoggedIn) dot = Color.FromArgb(229, 55, 43);
                        if (dot.HasValue)
                        {
                            float d = size.Width * 0.5f;
                            var rect = new RectangleF(size.Width - d, size.Height - d, d - 0.5f, d - 0.5f);
                            using (var ring = new SolidBrush(Color.FromArgb(20, 20, 20))) g.FillEllipse(ring, rect.X - 1, rect.Y - 1, rect.Width + 2, rect.Height + 2);
                            using (var b = new SolidBrush(dot.Value)) g.FillEllipse(b, rect);
                        }
                    }
                    ic = Icon.FromHandle(bmp.GetHicon());   // kept for the app's lifetime (five icons at most)
                }
            }
            catch { ic = baseIcon; }
            cache[state] = ic;
            return ic;
        }
    }
}
