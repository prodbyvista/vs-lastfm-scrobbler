// Real Windows 10 toast notifications: app name + icon, album cover, hero banner, buttons.
// Falls back to a tray balloon when toasts aren't available. C# 5.

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace ITunesScrobbler
{
    class Toast
    {
        public string Title = "", Body = "", Attribution, Url, Image, Hero;
        public bool DismissButton;
        public readonly List<KeyValuePair<string, string>> Buttons = new List<KeyValuePair<string, string>>();
        public Toast Button(string label, string target) { if (!string.IsNullOrEmpty(target)) Buttons.Add(new KeyValuePair<string, string>(label, target)); return this; }
    }

    static class ToastSender
    {
        const string Aumid = "V.LastfmScrobbler";
        static bool ready, warned;

        static string CacheDir { get { return Path.Combine(Settings.Dir, "cache"); } }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SetCurrentProcessExplicitAppUserModelID(string appID);

        // Registers the app's name and icon with Windows so toasts show "V's Last.fm Scrobbler".
        public static void Init(Icon appIcon)
        {
#if SMTC
            try
            {
                Directory.CreateDirectory(CacheDir);
                string iconPng = Path.Combine(CacheDir, "app-icon.png");
                using (var big = new Icon(appIcon, 256, 256)) using (var bmp = big.ToBitmap()) bmp.Save(iconPng, ImageFormat.Png);
                using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + Aumid))
                {
                    k.SetValue("DisplayName", "V's Last.fm Scrobbler");
                    k.SetValue("IconUri", iconPng);
                }
                SetCurrentProcessExplicitAppUserModelID(Aumid);
                ready = true;
            }
            catch (Exception ex) { Log.Write("Windows notifications unavailable, using tray balloons: " + ex.Message); }
#endif
        }

        static string X(string s) { return SecurityElement.Escape(s ?? ""); }

        static string FileUri(string path) { return new Uri(path).AbsoluteUri; }

        // Desktop apps can only show local images in toasts, so web covers are downloaded first.
        static string LocalImage(string img)
        {
            if (string.IsNullOrEmpty(img)) return null;
            if (!img.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return File.Exists(img) ? FileUri(img) : null;
            try
            {
                Directory.CreateDirectory(CacheDir);
                string name = "img-" + ((uint)img.GetHashCode()).ToString("x8") + ".jpg";
                string path = Path.Combine(CacheDir, name);
                if (!File.Exists(path))
                {
                    using (var wc = new WebClient()) wc.DownloadFile(img, path);
                    // keep the cache small
                    var old = new DirectoryInfo(CacheDir).GetFiles("img-*").OrderByDescending(f => f.LastWriteTimeUtc).Skip(60).ToList();
                    foreach (var f in old) try { f.Delete(); } catch { }
                }
                return FileUri(path);
            }
            catch { return null; }
        }

        // Returns false when a real toast couldn't be shown (caller falls back to a balloon).
        public static bool TryShow(Toast t)
        {
#if SMTC
            if (!ready) return false;
            try
            {
                var x = new StringBuilder();
                x.Append("<toast");
                if (!string.IsNullOrEmpty(t.Url)) x.Append(" activationType=\"protocol\" launch=\"").Append(X(t.Url)).Append('"');
                x.Append("><visual><binding template=\"ToastGeneric\">");
                x.Append("<text>").Append(X(t.Title)).Append("</text>");
                if (!string.IsNullOrEmpty(t.Body)) x.Append("<text>").Append(X(t.Body)).Append("</text>");
                if (!string.IsNullOrEmpty(t.Attribution)) x.Append("<text placement=\"attribution\">").Append(X(t.Attribution)).Append("</text>");
                string img = LocalImage(t.Image);
                if (img != null) x.Append("<image placement=\"appLogoOverride\" src=\"").Append(X(img)).Append("\"/>");
                string hero = LocalImage(t.Hero);
                if (hero != null) x.Append("<image placement=\"hero\" src=\"").Append(X(hero)).Append("\"/>");
                x.Append("</binding></visual>");
                if (t.Buttons.Count > 0 || t.DismissButton)
                {
                    x.Append("<actions>");
                    foreach (var b in t.Buttons.Take(t.DismissButton ? 4 : 5))
                        x.Append("<action content=\"").Append(X(b.Key)).Append("\" activationType=\"protocol\" arguments=\"").Append(X(b.Value)).Append("\"/>");
                    if (t.DismissButton) x.Append("<action content=\"Dismiss\" activationType=\"system\" arguments=\"dismiss\"/>");
                    x.Append("</actions>");
                }
                x.Append("</toast>");

                var doc = new Windows.Data.Xml.Dom.XmlDocument();
                doc.LoadXml(x.ToString());
                var n = new Windows.UI.Notifications.ToastNotification(doc);
                Windows.UI.Notifications.ToastNotificationManager.CreateToastNotifier(Aumid).Show(n);
                return true;
            }
            catch (Exception ex)
            {
                if (!warned) { warned = true; Log.Write("Couldn't show a Windows notification, using tray balloons: " + ex.Message); }
                return false;
            }
#else
            return false;
#endif
        }

        // Banner image for milestone toasts: the number on a glowing screen in a grey-green frame, like the app itself.
        // Drawn at half size and doubled, so the pixels stay crisp.
        public static string MilestoneHero(long number)
        {
            try
            {
                Directory.CreateDirectory(CacheDir);
                string path = Path.Combine(CacheDir, "hero-sat-" + number + ".png");
                if (File.Exists(path)) return path;
                const int W = 364, H = 180;
                string n = number.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
                using (var small = new Bitmap(W, H, PixelFormat.Format32bppRgb))
                using (var screen = new Bitmap(W - 16, H - 16, PixelFormat.Format32bppRgb))
                using (var bmp = new Bitmap(W * 2, H * 2, PixelFormat.Format32bppRgb))
                {
                    var r = new Rectangle(0, 0, screen.Width, screen.Height);
                    int scale = 6;
                    while (scale > 2 && Crt.Width(n, scale) > r.Width - 40) scale--;
                    Crt.Render(screen, new Crt.Backdrop(r.Width, r.Height, true), r, c =>
                    {
                        c.Text(n, (r.Width - Crt.Width(n, scale)) / 2, 18, Crt.Hi, scale, 96);
                        c.Text("scrobbles", (r.Width - Crt.Width("scrobbles", 2)) / 2, 114, Crt.Ph, 2, 32);
                    });
                    using (var g = Graphics.FromImage(small))
                    {
                        g.Clear(Theme.Bg);
                        g.DrawImage(screen, new Rectangle(8, 8, r.Width, r.Height), r, GraphicsUnit.Pixel);
                        Theme.Edge(g, new Rectangle(0, 0, W, H), true);
                        Theme.Edge(g, new Rectangle(7, 7, W - 14, H - 14), false);
                    }
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.NearestNeighbor;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.DrawImage(small, new Rectangle(0, 0, bmp.Width, bmp.Height), new Rectangle(0, 0, W, H), GraphicsUnit.Pixel);
                    }
                    bmp.Save(path, ImageFormat.Png);
                }
                return path;
            }
            catch { return null; }
        }
    }
}
