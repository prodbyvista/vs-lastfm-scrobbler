// The app's look: grey-green menu windows in the style of early-2000s games, with the information on small
// glowing monitor screens set into them.
//   Theme            colours and fonts of the windows, raised / sunken edges
//   Crt              the screens: draws light on black, works out the real bloom from it, adds scanlines and dark edges
//   CrtBox           a control showing such a screen. It's drawn once and kept until its content changes.
//   VButton, VCheck, VRadio, VSlider, VScroll, LcdInput, VWindow   the window parts
// C# 5 (built-in Windows compiler).

using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace ITunesScrobbler
{
    // ================================================================ window colours and fonts
    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(74, 87, 68);        // window
        public static readonly Color Well = Color.FromArgb(56, 66, 52);      // slider track, scrollbar track
        public static readonly Color TabBg = Color.FromArgb(65, 77, 60);     // tabs in the back
        public static readonly Color Light = Color.FromArgb(138, 151, 131);  // lit edge
        public static readonly Color Shade = Color.FromArgb(34, 41, 31);     // shaded edge
        public static readonly Color Text = Color.FromArgb(220, 227, 214);
        public static readonly Color Muted = Color.FromArgb(198, 208, 190);
        public static readonly Color Off = Color.FromArgb(146, 158, 138);    // disabled
        public static readonly Color Sel = Color.FromArgb(214, 196, 95);     // selected tab
        public static readonly Color SelBg = Color.FromArgb(140, 125, 46);   // selected menu item
        public static readonly Color SelText = Color.FromArgb(255, 248, 216);
        public static readonly Color Warn = Color.FromArgb(255, 200, 104);
        public static readonly Color Screen = Color.FromArgb(6, 24, 14);     // an unlit screen

        static readonly Dictionary<string, Font> fonts = new Dictionary<string, Font>();

        // Tahoma, like the old menus (Windows has it); sizes in pixels. Shared: never dispose these.
        public static Font Ui(int px = 13, bool bold = false)
        {
            string k = px + (bold ? "b" : "");
            lock (fonts)
            {
                Font f;
                if (!fonts.TryGetValue(k, out f)) fonts[k] = f = new Font("Tahoma", px, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel);
                return f;
            }
        }

        const TextFormatFlags Flags = TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;

        public static int Width(string text, Font f) { return TextRenderer.MeasureText(text ?? "", f, Size.Empty, Flags | TextFormatFlags.SingleLine).Width; }

        public static void Draw(Graphics g, string text, Font f, Rectangle r, Color c, TextFormatFlags more = TextFormatFlags.Left)
        {
            TextRenderer.DrawText(g, text ?? "", f, r, c, Flags | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | more);
        }

        // a 1 px edge: raised (lit from the top left) or sunken
        public static void Edge(Graphics g, Rectangle r, bool raised)
        {
            using (var a = new Pen(raised ? Light : Shade)) using (var b = new Pen(raised ? Shade : Light))
            {
                g.DrawLine(a, r.X, r.Y, r.Right - 2, r.Y); g.DrawLine(a, r.X, r.Y, r.X, r.Bottom - 2);
                g.DrawLine(b, r.X, r.Bottom - 1, r.Right - 1, r.Bottom - 1); g.DrawLine(b, r.Right - 1, r.Y, r.Right - 1, r.Bottom - 1);
            }
        }

        public static void Box(Graphics g, Rectangle r, Color c, bool raised)
        {
            using (var b = new SolidBrush(c)) g.FillRectangle(b, r);
            Edge(g, r, raised);
        }

        // an etched line across
        public static void Groove(Graphics g, int x1, int x2, int y)
        {
            using (var a = new Pen(Shade)) g.DrawLine(a, x1, y, x2, y);
            using (var b = new Pen(Light)) g.DrawLine(b, x1, y + 1, x2, y + 1);
        }

        // a small lit square with a soft glow around it
        public static void Led(Graphics g, int x, int y, int size, Color c)
        {
            for (int i = 4; i >= 1; i--)
                using (var b = new SolidBrush(Color.FromArgb(18, c))) g.FillRectangle(b, x - i, y - i, size + i * 2, size + i * 2);
            using (var b = new SolidBrush(c)) g.FillRectangle(b, x, y, size, size);
            using (var p = new Pen(Shade)) g.DrawRectangle(p, x, y, size - 1, size - 1);
        }

        // draws a tick mark by hand: no symbol font needed
        public static void Tick(Graphics g, Rectangle r, Color c)
        {
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var pts = new[] { new PointF(r.X + 3.5f, r.Y + 7f), new PointF(r.X + 6f, r.Y + 10f), new PointF(r.X + 11f, r.Y + 4f) };
            using (var p = new Pen(Color.FromArgb(70, c), 5f)) g.DrawLines(p, pts);
            using (var p = new Pen(c, 2f)) g.DrawLines(p, pts);
            g.SmoothingMode = old;
        }
    }

    // ================================================================ the glowing screens
    static class Crt
    {
        public static readonly Color Hi = Color.FromArgb(180, 255, 208);     // brightest: titles, numbers
        public static readonly Color Ph = Color.FromArgb(77, 240, 143);      // normal text
        public static readonly Color Dim = Color.FromArgb(52, 172, 101);     // labels
        public static readonly Color Unlit = Color.FromArgb(5, 17, 10);      // blocks that are off
        public static readonly Color Line = Color.FromArgb(20, 66, 40);
        public static readonly Color Amber = Color.FromArgb(255, 192, 86);
        public static readonly Color Red = Color.FromArgb(255, 126, 108);

        public const int Size = 21, LineH = 22;   // normal text

        // ---- the pixel font (VT323, SIL Open Font License), built into the .exe
        static PrivateFontCollection privateFonts;
        static FontFamily family;
        static readonly Dictionary<int, Font> fonts = new Dictionary<int, Font>(), others = new Dictionary<int, Font>();
        static readonly object gate = new object();

        [DllImport("gdi32.dll")]
        static extern IntPtr AddFontMemResourceEx(IntPtr data, int length, IntPtr reserved, ref int count);

        static void LoadFont()
        {
            if (family != null) return;
            try
            {
                using (var s = typeof(Crt).Assembly.GetManifestResourceStream("VT323.ttf"))
                {
                    if (s != null)
                    {
                        var data = new byte[s.Length];
                        int got = 0, n;
                        while (got < data.Length && (n = s.Read(data, got, data.Length - got)) > 0) got += n;
                        IntPtr mem = Marshal.AllocCoTaskMem(data.Length);   // has to stay for as long as the font is used
                        Marshal.Copy(data, 0, mem, data.Length);
                        privateFonts = new PrivateFontCollection();
                        privateFonts.AddMemoryFont(mem, data.Length);
                        try { int c = 0; AddFontMemResourceEx(mem, data.Length, IntPtr.Zero, ref c); } catch { }   // for text boxes
                        if (privateFonts.Families.Length > 0) family = privateFonts.Families[0];
                    }
                }
            }
            catch (Exception ex) { Log.Write("The pixel font couldn't be loaded: " + ex.Message); }
            if (family != null && !Draws(family)) { Log.Write("The pixel font doesn't work on this PC, using a Windows font"); family = null; }
            if (family == null) family = FontFamily.GenericMonospace;
        }

        // does anything show up when a letter is drawn with it?
        static bool Draws(FontFamily f)
        {
            try
            {
                using (var b = new Bitmap(24, 24)) using (var g = Graphics.FromImage(b)) using (var font = new Font(f, 21, FontStyle.Regular, GraphicsUnit.Pixel))
                {
                    g.Clear(Color.Black);
                    g.DrawString("A", font, Brushes.White, 2, 2);
                    for (int y = 0; y < 24; y++) for (int x = 0; x < 24; x++) if (b.GetPixel(x, y).R > 60) return true;
                }
            }
            catch { }
            return false;
        }

        public static Font Pixel(int px)
        {
            lock (gate)
            {
                Font f;
                if (fonts.TryGetValue(px, out f)) return f;
                LoadFont();
                float size = family.Name == "VT323" ? px : px * 0.66f;
                return fonts[px] = new Font(family, size, FontStyle.Regular, GraphicsUnit.Pixel);
            }
        }

        // letters the pixel font doesn't have (Japanese, Cyrillic, symbols...) come from a Windows font
        static Font Other(int px)
        {
            lock (gate)
            {
                Font f;
                if (!others.TryGetValue(px, out f)) others[px] = f = new Font("Segoe UI", px * 0.7f, FontStyle.Regular, GraphicsUnit.Pixel);
                return f;
            }
        }

        static bool Has(char c)
        {
            return c < 0x17F || (c >= 0x1FA && c <= 0x21B) || (c >= 0x1EA0 && c <= 0x1EF9) || c == 0x2013 || c == 0x2014 || (c >= 0x2018 && c <= 0x201E && c != 0x201B)
                || (c >= 0x2020 && c <= 0x2022) || c == 0x2026 || c == 0x20AC || c == 0x2122;
        }

        static readonly StringFormat Tight = MakeTight();
        static StringFormat MakeTight()
        {
            var f = new StringFormat(StringFormat.GenericTypographic);
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap | StringFormatFlags.NoClip;
            return f;
        }
        static readonly Graphics ruler = Graphics.FromImage(new Bitmap(1, 1));

        static float OtherWidth(string s, int px) { lock (ruler) return ruler.MeasureString(s, Other(px), 10000, Tight).Width; }

        public static float WidthF(string s, int px = Size)
        {
            if (string.IsNullOrEmpty(s)) return 0;
            float w = 0; int own = 0;
            for (int i = 0; i < s.Length; )
            {
                if (Has(s[i])) { own++; i++; continue; }
                int j = i;
                while (j < s.Length && !Has(s[j])) j++;
                w += OtherWidth(s.Substring(i, j - i), px);
                i = j;
            }
            return w + own * px * 0.4f;   // every letter of the pixel font is 0.4 em wide
        }

        public static int Width(string s, int px = Size) { return (int)Math.Ceiling(WidthF(s, px)); }

        // shortened with ".." when it's wider than max
        public static string Fit(string s, int max, int px = Size)
        {
            s = s ?? "";
            if (WidthF(s, px) <= max) return s;
            int n = s.Length;
            while (n > 0 && WidthF(s.Substring(0, n), px) + px * 0.8f > max) n--;
            if (n > 0 && char.IsHighSurrogate(s[n - 1])) n--;
            return s.Substring(0, n).TrimEnd() + "..";
        }

        // split into lines no wider than max; long words are cut
        public static List<string> Wrap(string s, int max, int px = Size)
        {
            var lines = new List<string>();
            foreach (var part in (s ?? "").Replace("\r", "").Split('\n'))
            {
                string rest = part;
                while (WidthF(rest, px) > max)
                {
                    int n = rest.Length;
                    if (n * px * 0.4f > max * 1.5f) n = Math.Max(1, (int)(max * 1.5f / (px * 0.4f)));
                    while (n > 1 && WidthF(rest.Substring(0, n), px) > max) n--;
                    int cut = rest.LastIndexOf(' ', Math.Min(n, rest.Length - 1));
                    if (cut < n / 3) cut = n;
                    lines.Add(rest.Substring(0, cut).TrimEnd());
                    rest = rest.Substring(cut).TrimStart();
                }
                lines.Add(rest);
            }
            return lines;
        }

        internal static void DrawText(Graphics g, string s, float x, int y, int lineH, Color c, int px)
        {
            if (string.IsNullOrEmpty(s)) return;
            float top = y + (lineH - px) / 2f;
            using (var b = new SolidBrush(c))
                for (int i = 0; i < s.Length; )
                {
                    bool own = Has(s[i]);
                    int j = i;
                    while (j < s.Length && Has(s[j]) == own) j++;
                    string run = s.Substring(i, j - i);
                    if (own) { g.DrawString(run, Pixel(px), b, x, top, Tight); x += run.Length * px * 0.4f; }
                    else { g.DrawString(run, Other(px), b, x, y + (lineH - px * 0.93f) / 2f, Tight); x += OtherWidth(run, px); }
                    i = j;
                }
        }

        // ---- an unlit screen of a given size: a little brighter in the middle, dark towards the edges
        public class Backdrop
        {
            public readonly int W, H;
            public readonly int[] Px;       // background colour
            public readonly int[] Fx, Fy;   // how dark the edges are (0..256)
            public Backdrop(int w, int h, bool glass)
            {
                W = w; H = h; Px = new int[w * h]; Fx = Edge(w); Fy = Edge(h);
                float cx = w * .5f, cy = h * .45f, rx = w * .707f, ry = h * .778f;
                for (int y = 0; y < h; y++)
                {
                    // a faint reflection on the upper part of the glass
                    float gl = glass && y < h * .42f ? .05f - .038f * y / (h * .42f) : 0;
                    for (int x = 0; x < w; x++)
                    {
                        float dx = (x - cx) / rx, dy = (y - cy) / ry, t = Math.Min(1f, (float)Math.Sqrt(dx * dx + dy * dy));
                        float r, g, b;
                        if (t < .55f) { t /= .55f; r = 12 - 6 * t; g = 42 - 18 * t; b = 25 - 11 * t; }
                        else { t = (t - .55f) / .45f; r = 6 - 4 * t; g = 24 - 15 * t; b = 14 - 9 * t; }
                        r += (210 - r) * gl; g += (255 - g) * gl; b += (225 - b) * gl;
                        Px[y * w + x] = ((int)(r + .5f) << 16) | ((int)(g + .5f) << 8) | (int)(b + .5f);
                    }
                }
            }
            static int[] Edge(int n)
            {
                var f = new int[n];
                for (int i = 0; i < n; i++)
                {
                    float d = Math.Min(i, n - 1 - i) + .5f;
                    double soft = 1 - .30 * Math.Exp(-d * d / 200.0), near = 1 - .38 * Math.Exp(-d * d / 7.0);
                    f[i] = (int)(256 * soft * near);
                }
                return f;
            }
        }

        // ---- light -> screen
        static int[] src = new int[0], hr = new int[0], hg = new int[0], hb = new int[0], qr = new int[0], qg = new int[0], qb = new int[0], tmp = new int[0];
        const int Reach = 26;   // how far the bloom spreads

        static void Need(ref int[] a, int n) { if (a.Length < n) a = new int[n]; }

        // gives the working memory back when the windows close
        public static void Free() { lock (gate) { src = hr = hg = hb = qr = qg = qb = tmp = new int[0]; } }

        // Draws the part r of a screen into dst. 'draw' paints light on black; images it adds go on top without glowing.
        public static void Render(Bitmap dst, Backdrop bd, Rectangle r, Action<CrtG> draw)
        {
            r.Intersect(new Rectangle(0, 0, bd.W, bd.H));
            if (r.Width <= 0 || r.Height <= 0) return;
            var e = r; e.Inflate(Reach, Reach); e.Intersect(new Rectangle(0, 0, bd.W, bd.H));
            int w = e.Width, h = e.Height;
            var images = new List<KeyValuePair<Rectangle, Image>>();
            lock (gate)
            {
                using (var lit = new Bitmap(w, h, PixelFormat.Format32bppRgb))
                {
                    using (var g = Graphics.FromImage(lit))
                    {
                        g.Clear(Color.Black);
                        g.TranslateTransform(-e.X, -e.Y);
                        g.TextRenderingHint = TextRenderingHint.AntiAlias;
                        draw(new CrtG(g, e, images));
                    }
                    Need(ref src, w * h);
                    var d = lit.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
                    for (int y = 0; y < h; y++) Marshal.Copy(new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), src, y * w, w);
                    lit.UnlockBits(d);
                }
                Bloom(w, h);
                Compose(dst, bd, r, e);
            }
            if (images.Count == 0) return;
            using (var g = Graphics.FromImage(dst))
            {
                g.SetClip(r);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                foreach (var im in images) g.DrawImage(im.Value, im.Key);
                g.PixelOffsetMode = PixelOffsetMode.Default;
                // the pictures are behind the same glass: scanlines go over them too, just lighter
                using (var b = new SolidBrush(Color.FromArgb(34, 0, 0, 0)))
                    foreach (var im in images)
                        for (int y = im.Key.Y + (3 - im.Key.Y % 3) % 3; y < im.Key.Bottom; y += 3) g.FillRectangle(b, im.Key.X, y, im.Key.Width, 1);
            }
        }

        // two blurs of the light, a tight one and a wide one, worked out at half and quarter size
        static void Bloom(int w, int h)
        {
            int hw = (w + 1) / 2, hh = (h + 1) / 2, qw = (hw + 1) / 2, qh = (hh + 1) / 2;
            Need(ref hr, hw * hh); Need(ref hg, hw * hh); Need(ref hb, hw * hh); Need(ref tmp, hw * hh);
            Need(ref qr, qw * qh); Need(ref qg, qw * qh); Need(ref qb, qw * qh);
            for (int y = 0; y < hh; y++)
            {
                int a = y * 2 * w, b = Math.Min(y * 2 + 1, h - 1) * w;
                for (int x = 0; x < hw; x++)
                {
                    int x0 = x * 2, x1 = Math.Min(x0 + 1, w - 1);
                    int p = src[a + x0], q = src[a + x1], s = src[b + x0], t = src[b + x1], i = y * hw + x;
                    // 4x the value: keeps some precision through the blurs
                    hr[i] = ((p >> 16) & 255) + ((q >> 16) & 255) + ((s >> 16) & 255) + ((t >> 16) & 255);
                    hg[i] = ((p >> 8) & 255) + ((q >> 8) & 255) + ((s >> 8) & 255) + ((t >> 8) & 255);
                    hb[i] = (p & 255) + (q & 255) + (s & 255) + (t & 255);
                }
            }
            One(hr, qr, hw, hh, qw, qh); One(hg, qg, hw, hh, qw, qh); One(hb, qb, hw, hh, qw, qh);
        }

        static void One(int[] half, int[] quarter, int hw, int hh, int qw, int qh)
        {
            for (int y = 0; y < qh; y++)
            {
                int a = y * 2 * hw, b = Math.Min(y * 2 + 1, hh - 1) * hw;
                for (int x = 0; x < qw; x++) { int x0 = x * 2, x1 = Math.Min(x0 + 1, hw - 1); quarter[y * qw + x] = (half[a + x0] + half[a + x1] + half[b + x0] + half[b + x1]) >> 2; }
            }
            Blur(half, hw, hh, 2); Blur(half, hw, hh, 1);
            Blur(quarter, qw, qh, 2); Blur(quarter, qw, qh, 2); Blur(quarter, qw, qh, 2);
            // both together, still at half size (tight x 0.62, wide x 0.62)
            for (int y = 0; y < hh; y++)
            {
                int qy = y >> 1, qy2 = Math.Max(0, Math.Min(qh - 1, qy + ((y & 1) == 0 ? -1 : 1)));
                for (int x = 0; x < hw; x++)
                {
                    int qx = x >> 1, qx2 = Math.Max(0, Math.Min(qw - 1, qx + ((x & 1) == 0 ? -1 : 1)));
                    int wide = (9 * quarter[qy * qw + qx] + 3 * quarter[qy * qw + qx2] + 3 * quarter[qy2 * qw + qx] + quarter[qy2 * qw + qx2]) >> 4;
                    int i = y * hw + x;
                    half[i] = (half[i] * 158 + wide * 158) >> 8;
                }
            }
        }

        // box blur, sideways and then down
        static void Blur(int[] a, int w, int h, int r)
        {
            int n = r * 2 + 1, mul = 65536 / n;
            for (int y = 0; y < h; y++)
            {
                int o = y * w, sum = a[o] * (r + 1);
                for (int i = 1; i <= r; i++) sum += a[o + Math.Min(i, w - 1)];
                for (int x = 0; x < w; x++)
                {
                    tmp[o + x] = (int)(((long)sum * mul) >> 16);
                    sum += a[o + Math.Min(x + r + 1, w - 1)] - a[o + Math.Max(x - r, 0)];
                }
            }
            for (int x = 0; x < w; x++)
            {
                int sum = tmp[x] * (r + 1);
                for (int i = 1; i <= r; i++) sum += tmp[Math.Min(i, h - 1) * w + x];
                for (int y = 0; y < h; y++)
                {
                    a[y * w + x] = (int)(((long)sum * mul) >> 16);
                    sum += tmp[Math.Min(y + r + 1, h - 1) * w + x] - tmp[Math.Max(y - r, 0) * w + x];
                }
            }
        }

        static void Compose(Bitmap dst, Backdrop bd, Rectangle r, Rectangle e)
        {
            int w = e.Width, h = e.Height, hw = (w + 1) / 2, hh = (h + 1) / 2;
            var row = new int[r.Width];
            var d = dst.LockBits(r, ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
            for (int yy = 0; yy < r.Height; yy++)
            {
                int sy = r.Y + yy, y = sy - e.Y;
                int h0 = (y >> 1) * hw, h1 = Math.Max(0, Math.Min(hh - 1, (y >> 1) + ((y & 1) == 0 ? -1 : 1))) * hw;
                int fy = bd.Fy[sy] * (sy % 3 == 0 ? 205 : 256) >> 8;   // every third line is darker: scanlines
                for (int xx = 0; xx < r.Width; xx++)
                {
                    int sx = r.X + xx, x = sx - e.X;
                    int a = x >> 1, b = Math.Max(0, Math.Min(hw - 1, a + ((x & 1) == 0 ? -1 : 1)));
                    int p = src[y * w + x], q = bd.Px[sy * bd.W + sx];
                    // the bloom, smoothly enlarged (sums of 16, values are 4x: >> 6)
                    int br = (9 * hr[h0 + a] + 3 * hr[h0 + b] + 3 * hr[h1 + a] + hr[h1 + b]) >> 6;
                    int bg = (9 * hg[h0 + a] + 3 * hg[h0 + b] + 3 * hg[h1 + a] + hg[h1 + b]) >> 6;
                    int bb = (9 * hb[h0 + a] + 3 * hb[h0 + b] + 3 * hb[h1 + a] + hb[h1 + b]) >> 6;
                    int cr = ((p >> 16) & 255) + ((q >> 16) & 255) + br, cg = ((p >> 8) & 255) + ((q >> 8) & 255) + bg, cb = (p & 255) + (q & 255) + bb;
                    int top = cr > cg ? cr : cg; if (cb > top) top = cb;
                    if (top > 255) { cr = cr * 255 / top; cg = cg * 255 / top; cb = cb * 255 / top; }   // too bright: keep the hue
                    int f = bd.Fx[sx] * fy >> 8;
                    row[xx] = unchecked((int)0xFF000000) | (cr * f >> 8) << 16 | (cg * f >> 8) << 8 | (cb * f >> 8);
                }
                Marshal.Copy(row, 0, new IntPtr(d.Scan0.ToInt64() + (long)yy * d.Stride), r.Width);
            }
            dst.UnlockBits(d);
        }
    }

    // what a screen's content is drawn with
    class CrtG
    {
        public readonly Graphics G;
        public readonly Rectangle Clip;   // only this part is needed right now
        readonly List<KeyValuePair<Rectangle, Image>> images;
        public CrtG(Graphics g, Rectangle clip, List<KeyValuePair<Rectangle, Image>> list) { G = g; Clip = clip; images = list; }

        public void Text(string s, float x, int y, Color c, int px = Crt.Size, int lineH = Crt.LineH)
        {
            if (y > Clip.Bottom || y + lineH < Clip.Top) return;
            Crt.DrawText(G, s, x, y, lineH, c, px);
        }
        public void Right(string s, int right, int y, Color c, int px = Crt.Size, int lineH = Crt.LineH) { Text(s, right - Crt.WidthF(s, px), y, c, px, lineH); }
        public void Fill(Rectangle r, Color c) { if (r.IntersectsWith(Clip)) using (var b = new SolidBrush(c)) G.FillRectangle(b, r); }
        public void Frame(Rectangle r, Color c) { if (r.IntersectsWith(Clip)) using (var p = new Pen(c)) G.DrawRectangle(p, r.X, r.Y, r.Width - 1, r.Height - 1); }
        public void Image(Image img, Rectangle r) { if (r.IntersectsWith(Clip)) images.Add(new KeyValuePair<Rectangle, Image>(r, img)); }

        // "....." between a name and its number, or "- - -" across a list
        public void Dots(int x1, int x2, int y, int size = 2, int step = 5)
        {
            if (x2 <= x1 || y > Clip.Bottom || y + size < Clip.Top) return;
            using (var b = new SolidBrush(Crt.Line)) for (int x = x2 - size; x >= x1; x -= step) G.FillRectangle(b, x, y, size, 2);
        }

        // the cover, or the first letter in a frame while it loads / when there is none
        public void Cover(Image img, string letter, Rectangle r, int px)
        {
            if (img != null) { Image(img, r); return; }
            Frame(r, Crt.Line);
            string s = string.IsNullOrEmpty(letter) ? "?" : letter.Substring(0, 1).ToUpperInvariant();
            Text(s, r.X + (r.Width - Crt.WidthF(s, px)) / 2f, r.Y, Crt.Dim, px, r.Height);
        }

        // the row of blocks used for progress
        public void Blocks(Rectangle r, int count, double part)
        {
            for (int i = 0; i < count; i++)
            {
                int x0 = r.X + (r.Width + 2) * i / count, x1 = r.X + (r.Width + 2) * (i + 1) / count - 2;
                Fill(new Rectangle(x0, r.Y, x1 - x0, r.Height), i < part * count - .001 ? Crt.Ph : Crt.Unlit);
            }
        }
    }

    // a screen set into a window
    class CrtBox : Control
    {
        readonly bool flat;
        Crt.Backdrop back;
        Bitmap shown;
        bool stale = true;
        public Action<CrtG> Content;

        public CrtBox(bool noGlass = false)
        {
            flat = noGlass;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
            BackColor = Theme.Screen; TabStop = false;
        }

        protected virtual void DrawScreen(CrtG g) { if (Content != null) Content(g); }

        public void Redraw() { stale = true; Invalidate(); }

        // only this part changed: much less work than the whole screen
        public void Redraw(Rectangle part)
        {
            if (stale || shown == null) { Redraw(); return; }
            Crt.Render(shown, back, part, DrawScreen);
            Invalidate(part);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Width < 2 || Height < 2) return;
            if (shown == null || shown.Width != Width || shown.Height != Height)
            {
                if (shown != null) shown.Dispose();
                shown = new Bitmap(Width, Height, PixelFormat.Format32bppRgb);
                back = new Crt.Backdrop(Width, Height, !flat);
                stale = true;
            }
            if (stale) { stale = false; Crt.Render(shown, back, new Rectangle(0, 0, Width, Height), DrawScreen); }
            e.Graphics.DrawImage(shown, e.ClipRectangle, e.ClipRectangle, GraphicsUnit.Pixel);
            Theme.Edge(e.Graphics, new Rectangle(0, 0, Width, Height), false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && shown != null) { shown.Dispose(); shown = null; }
            base.Dispose(disposing);
        }
    }

    // ================================================================ window parts
    class VButton : Button
    {
        bool over, down;
        Color accent = Theme.Text;
        public Color Accent { set { accent = value; Invalidate(); } }

        public VButton(string text, int width = 0)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            Font = Theme.Ui(); UseMnemonic = false; Cursor = Cursors.Hand;
            Caption(text, width);
        }

        public void Caption(string text, int width = 0) { Text = text; Size = new Size(width > 0 ? width : Theme.Width(text, Font) + 28, 26); Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); base.OnEnabledChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            bool press = down && over;
            var r = ClientRectangle;
            Theme.Box(e.Graphics, r, press ? Theme.TabBg : Theme.Bg, !press);
            int o = press ? 1 : 0;
            Theme.Draw(e.Graphics, Text, Font, new Rectangle(14 + o, o, r.Width - 16, r.Height - 1), !Enabled ? Theme.Off : over ? Color.White : accent);
            if (Focused && ShowFocusCues) using (var p = new Pen(Theme.Off) { DashStyle = DashStyle.Dot }) e.Graphics.DrawRectangle(p, 3, 3, r.Width - 7, r.Height - 7);
        }
    }

    // a checkbox with an optional explanation under it
    class VCheck : CheckBox
    {
        string sub = "";
        bool over;
        public string Sub { set { sub = value ?? ""; Fit(); Invalidate(); } }

        public VCheck(string text, bool on, string explain = "")
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            Font = Theme.Ui(); UseMnemonic = false; Cursor = Cursors.Hand; AutoSize = false;
            Text = text; Checked = on; Sub = explain;
        }

        void Fit() { Size = new Size(25 + Math.Max(Theme.Width(Text, Font), Theme.Width(sub, Font)) + 4, sub == "" ? 18 : 37); }
        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            var box = new Rectangle(0, 1, 15, 15);
            Theme.Box(g, box, Theme.Screen, false);
            if (Checked) Theme.Tick(g, box, Color.FromArgb(92, 255, 157));
            Theme.Draw(g, Text, Font, new Rectangle(25, 0, Width - 25, 17), over ? Color.White : Theme.Text);
            if (sub != "") Theme.Draw(g, sub, Font, new Rectangle(25, 19, Width - 25, 17), Theme.Muted);
            if (Focused && ShowFocusCues) using (var p = new Pen(Theme.Off) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 22, 0, Width - 23, 17);
        }
    }

    class VRadio : RadioButton
    {
        bool over;
        public VRadio(string text, bool on)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            Font = Theme.Ui(); UseMnemonic = false; Cursor = Cursors.Hand; AutoSize = false; Checked = on;
            Caption(text);
        }
        public void Caption(string text) { if (Text == text) return; Text = text; Size = new Size(20 + Theme.Width(text, Font) + 4, 18); Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { over = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { over = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(Theme.Screen)) g.FillEllipse(b, 1, 2, 12, 12);
            using (var p = new Pen(Theme.Shade)) g.DrawArc(p, 1, 2, 12, 12, 135, 180);
            using (var p = new Pen(Theme.Light)) g.DrawArc(p, 1, 2, 12, 12, -45, 180);
            if (Checked)
            {
                using (var b = new SolidBrush(Color.FromArgb(70, 92, 255, 157))) g.FillEllipse(b, 3, 4, 8, 8);
                using (var b = new SolidBrush(Color.FromArgb(92, 255, 157))) g.FillEllipse(b, 4.5f, 5.5f, 5, 5);
            }
            g.SmoothingMode = SmoothingMode.Default;
            Theme.Draw(g, Text, Font, new Rectangle(20, 0, Width - 20, 17), over ? Color.White : Checked ? Theme.Text : Theme.Muted);
            if (Focused && ShowFocusCues) using (var p = new Pen(Theme.Off) { DashStyle = DashStyle.Dot }) g.DrawRectangle(p, 17, 0, Width - 18, 17);
        }
    }

    // a slider with a mark for each of its steps
    class VSlider : Control
    {
        readonly long[] steps;
        long value;
        bool drag;
        public event Action Moved;

        public VSlider(long[] values, long start)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.Selectable, true);
            steps = values; value = start; Cursor = Cursors.Hand; TabStop = true; Height = 24;
        }

        public long Value { get { return value; } set { if (this.value == value) return; this.value = value; Invalidate(); } }

        int X(double pos) { return 4 + (int)Math.Round((Width - 9) * pos / (steps.Length - 1)); }

        // typed values can sit between two marks
        double Pos()
        {
            if (value <= steps[0]) return 0;
            for (int i = 1; i < steps.Length; i++) if (value <= steps[i]) return i - 1 + (value - steps[i - 1]) / (double)(steps[i] - steps[i - 1]);
            return steps.Length - 1;
        }

        void Set(int i)
        {
            i = Math.Max(0, Math.Min(steps.Length - 1, i));
            if (steps[i] == value) return;
            Value = steps[i];
            if (Moved != null) Moved();
        }

        int At(int x) { return (int)Math.Round((x - 4) * (steps.Length - 1) / (double)Math.Max(1, Width - 9)); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { Focus(); drag = true; Set(At(e.X)); } }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (drag) Set(At(e.X)); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = false; }
        protected override bool IsInputKey(Keys k) { return k == Keys.Left || k == Keys.Right || base.IsInputKey(k); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            double p = Pos();
            if (e.KeyCode == Keys.Left) Set((int)Math.Ceiling(p) - 1);
            else if (e.KeyCode == Keys.Right) Set((int)Math.Floor(p) + 1);
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            Theme.Box(g, new Rectangle(0, 6, Width, 4), Theme.Well, false);
            using (var p = new Pen(Theme.Muted)) for (int i = 0; i < steps.Length; i++) g.DrawLine(p, X(i), 18, X(i), 22);
            Theme.Box(g, new Rectangle(X(Pos()) - 4, 0, 9, 16), Focused && ShowFocusCues ? Theme.Off : Theme.Bg, true);
        }
    }

    // the scrollbar next to a screen, with arrow buttons
    class VScroll : Control
    {
        int max, page, pos, dragY, dragPos, held;   // held: -1 / 1 while an arrow is pressed
        bool drag;
        readonly Timer repeat = new Timer { Interval = 60 };
        int wait;
        public int Step = 3;
        public event Action Moved;
        const int B = 17;

        public VScroll()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque, true);
            SetStyle(ControlStyles.Selectable, false);
            Width = B; TabStop = false;
            repeat.Tick += (s, e) => { if (wait > 0) wait--; else Go(pos + held * Step); };
        }

        public int Pos { get { return pos; } }
        public bool AtEnd { get { return pos >= max - page; } }

        public void Set(int content, int visible, int at)
        {
            max = content; page = visible; pos = Math.Max(0, Math.Min(at, Math.Max(0, max - page)));
            Invalidate();
        }

        public void Go(int p)
        {
            p = Math.Max(0, Math.Min(p, Math.Max(0, max - page)));
            if (p == pos) return;
            pos = p; Invalidate();
            if (Moved != null) Moved();
        }

        public void Wheel(int delta) { Go(pos - Math.Sign(delta) * Step * 3); }

        Rectangle Thumb()
        {
            if (page <= 0 || max <= page) return Rectangle.Empty;
            int track = Height - B * 2, th = Math.Max(Math.Min(24, track), (int)((long)track * page / max));
            return new Rectangle(0, B + (int)((long)(track - th) * pos / (max - page)), Width, th);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            var t = Thumb();
            if (e.Button != MouseButtons.Left || t.IsEmpty) return;
            if (e.Y < B || e.Y >= Height - B) { held = e.Y < B ? -1 : 1; wait = 5; Go(pos + held * Step); repeat.Start(); Invalidate(); }
            else if (t.Contains(e.Location)) { drag = true; dragY = e.Y; dragPos = pos; }
            else Go(pos + (e.Y < t.Y ? -page : page) * 9 / 10);
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (drag) Go(dragPos + (int)((long)(e.Y - dragY) * (max - page) / Math.Max(1, Height - B * 2 - Thumb().Height)));
        }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); drag = false; held = 0; repeat.Stop(); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Well);
            for (int i = -1; i <= 1; i += 2)
            {
                var r = new Rectangle(0, i < 0 ? 0 : Height - B, Width, B);
                Theme.Box(g, r, Theme.Bg, held != i);
                int cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
                using (var p = new Pen(Theme.Text)) for (int k = 0; k < 4; k++) g.DrawLine(p, cx - k, cy + i * (2 - k), cx + k + (k == 0 ? .01f : 0), cy + i * (2 - k));
            }
            var t = Thumb();
            if (!t.IsEmpty) Theme.Box(g, t, Theme.Bg, true);
        }

        protected override void Dispose(bool disposing) { if (disposing) repeat.Dispose(); base.Dispose(disposing); }
    }

    // a text field that looks like a small screen
    class LcdInput : Panel
    {
        public readonly TextBox Box = new TextBox();
        public LcdInput(string text, bool secret = false)
        {
            BackColor = Theme.Screen; Height = 26; Cursor = Cursors.IBeam;
            Box.BorderStyle = BorderStyle.None; Box.BackColor = Theme.Screen; Box.ForeColor = Crt.Hi;
            try { Box.Font = Crt.Pixel(20); } catch { Box.Font = Theme.Ui(15); }
            Box.Text = text ?? "";
            if (secret) Box.PasswordChar = '*';
            Controls.Add(Box);
            Click += (s, e) => Box.Focus();
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Box != null) Box.SetBounds(8, Math.Max(1, (Height - Box.Height) / 2), Math.Max(10, Width - 14), Box.Height);
        }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); Theme.Edge(e.Graphics, ClientRectangle, false); }
    }

    // ================================================================ the window itself: frame, title bar, buttons
    class VWindow : Form
    {
        protected const int TitleH = 29;
        readonly bool canMinimize;
        int hot, down;   // 1 = close, 2 = minimize

        public VWindow(bool minimize)
        {
            canMinimize = minimize;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.Bg; ForeColor = Theme.Text; Font = Theme.Ui();
            AutoScaleMode = AutoScaleMode.None;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        // a shadow, and minimizing from the taskbar, for a window without Windows' own frame
        protected override CreateParams CreateParams
        {
            get { var cp = base.CreateParams; cp.ClassStyle |= 0x20000; cp.Style |= 0x80000 | (canMinimize ? 0x20000 : 0); return cp; }
        }

        Rectangle Btn(int i) { return new Rectangle(Width - 9 - 19 * i - 7 * (i - 1), 7, 19, 17); }
        int ButtonAt(Point p) { return Btn(1).Contains(p) ? 1 : canMinimize && Btn(2).Contains(p) ? 2 : 0; }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg != 0x84 || (int)m.Result != 1) return;   // WM_NCHITTEST: the title bar moves the window
            long l = m.LParam.ToInt64();
            var p = PointToClient(new Point((short)(l & 0xFFFF), (short)((l >> 16) & 0xFFFF)));
            if (p.Y >= 0 && p.Y < TitleH && ButtonAt(p) == 0) m.Result = (IntPtr)2;
        }

        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); SetHot(ButtonAt(e.Location)); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); SetHot(0); }
        void SetHot(int h) { if (h == hot) return; hot = h; Cursor = h != 0 ? Cursors.Hand : Cursors.Default; Invalidate(new Rectangle(0, 0, Width, TitleH)); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); if (e.Button == MouseButtons.Left) { down = ButtonAt(e.Location); if (down != 0) Invalidate(new Rectangle(0, 0, Width, TitleH)); } }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            int b = down; down = 0;
            if (b == 0) return;
            Invalidate(new Rectangle(0, 0, Width, TitleH));
            if (ButtonAt(e.Location) != b) return;
            if (b == 1) Close(); else WindowState = FormWindowState.Minimized;
        }
        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(new Rectangle(0, 0, Width, TitleH)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            Theme.Edge(g, ClientRectangle, true);
            int x = 11;
            if (Icon != null) try { using (var small = new Icon(Icon, 16, 16)) g.DrawIcon(small, new Rectangle(x, 7, 16, 16)); x += 24; } catch { }
            Theme.Draw(g, Text, Font, new Rectangle(x, 1, Width - x - 70, TitleH), Theme.Text);
            for (int i = 1; i <= (canMinimize ? 2 : 1); i++)
            {
                var r = Btn(i);
                Theme.Box(g, r, Theme.Bg, down != i);
                using (var p = new Pen(hot == i ? Color.White : Theme.Text))
                    if (i == 2) g.DrawLine(p, r.X + 6, r.Bottom - 6, r.Right - 7, r.Bottom - 6);
                    else for (int k = 0; k < 2; k++) { g.DrawLine(p, r.X + 6 + k, r.Y + 5, r.X + 11 + k, r.Y + 11); g.DrawLine(p, r.X + 11 + k, r.Y + 5, r.X + 6 + k, r.Y + 11); }
            }
        }
    }
}
